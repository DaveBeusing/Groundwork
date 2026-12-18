Set-StrictMode -Version Latest

function Get-CiProjectGraph {
    param([Parameter(Mandatory)][string] $RepositoryRoot)
    $root = [IO.Path]::GetFullPath($RepositoryRoot).TrimEnd([IO.Path]::DirectorySeparatorChar)
    $projects = [ordered]@{}
    foreach ($directory in 'src', 'tests', 'benchmarks', 'eng') {
        foreach ($file in Get-ChildItem -LiteralPath (Join-Path $root $directory) -Filter '*.csproj' -File -Recurse) {
            if ($file.FullName -match '[/\\](artifacts|obj|bin)[/\\]') { continue }
            $relative = [IO.Path]::GetRelativePath($root, $file.FullName).Replace('\', '/')
            [xml] $xml = Get-Content -LiteralPath $file.FullName -Raw
            $references = @()
            $linked = @()
            foreach ($kind in 'ProjectReference', 'Compile') {
                foreach ($item in $xml.SelectNodes("//$kind")) {
                    $include = $item.GetAttribute('Include').Replace('$(GroundworkRoot)', $root)
                    if ($include -match '\$\(|[*?]') { throw "Unresolved $kind in $relative; update the CI graph explicitly." }
                    $absolute = [IO.Path]::GetFullPath((Join-Path $file.DirectoryName $include))
                    if (-not $absolute.StartsWith($root + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
                        throw "CI input escapes repository: $relative"
                    }
                    $inputPath = [IO.Path]::GetRelativePath($root, $absolute).Replace('\', '/')
                    if ($kind -eq 'ProjectReference') { $references += $inputPath } else { $linked += $inputPath }
                }
            }
            $projects[$relative] = [pscustomobject]@{ References = $references; Linked = $linked }
        }
    }
    [pscustomobject]@{ Root = $root; Projects = $projects }
}

function Get-ValidationScope {
    param(
        [AllowEmptyCollection()][string[]] $Paths,
        [Parameter(Mandatory)][string] $RepositoryRoot,
        [object] $Graph
    )
    if ($null -eq $Graph) { $Graph = Get-CiProjectGraph -RepositoryRoot $RepositoryRoot }
    $paths = @($Paths | ForEach-Object { $_.Replace('\', '/') -replace '^\./', '' } | Sort-Object -Unique)
    $editorialOnly = $paths.Count -gt 0 -and @($paths | Where-Object { $_ -notmatch '^(AGENTS\.md|README\.md)$' }).Count -eq 0
    $e0Pattern = '^(tests/Groundwork\.Rendering\.D3D12\.Tests/NativeSceneE0[^/]*\.cs|docs/architecture/native-gpu-e0-profile\.md)$'
    $e0Only = $paths.Count -gt 0 -and [bool]($paths -match $e0Pattern) -and @($paths | Where-Object { $_ -notmatch $e0Pattern -and $_ -notmatch '^(AGENTS\.md|README\.md)$' }).Count -eq 0
    # Preserve the prior predicates as a floor; dependency closure can only add coverage.
    $patterns = @{
        'validate-audio' = '^(\.github/workflows/windows-ci\.yml$|src/Groundwork\.(Audio|Platform\.Windows)/|tests/Groundwork\.(Audio|Platform\.Windows)\.Tests/|Groundwork\.slnx$|Directory\.Build\..+|global\.json$|NuGet\.Config$)'
        'validate-cooker' = '^(\.github/workflows/windows-ci\.yml$|eng/(StaticGlbCooker/|(Test-StaticGlbCooker|Test-StaticGlbFixtures)\.py$|fixtures/static-glb/)|src/Groundwork\.(Core|Rendering)/|Directory\.Build\..+|Directory\.Packages\.props$|global\.json$|NuGet\.Config$)'
        'validate-aggregate' = '^(\.github/workflows/windows-ci\.yml$|src/Groundwork\.Voxels/Aggregate[^/]*\.cs$|tests/Groundwork\.Voxels\.Tests/Aggregate[^/]*\.cs$|benchmarks/Groundwork\.AggregatePrototype/|Directory\.Build\..+|Directory\.Packages\.props$|global\.json$|NuGet\.Config$)'
        'validate-solver' = '^(\.github/workflows/windows-ci\.yml$|src/Groundwork\.Physics\.Bepu/|tests/Groundwork\.Physics\.Bepu\.Tests/|src/Groundwork\.Voxels/VolumePhysics|tests/Groundwork\.Voxels\.Tests/VolumePhysics|benchmarks/Groundwork\.SolverPrototype/|eng/(Confirm-BepuDependencies|Test-SolverPackageManifest|New-PackageManifest|Stage-VerifiedPackages|Test-IsolatedNuGetConsumer)\.ps1$|Directory\.Build\..+|Directory\.Packages\.props$|global\.json$|NuGet\.Config$)'
        'validate-orbit' = '^(\.github/workflows/windows-ci\.yml$|docs/architecture/native-gpu-e0-profile\.md$|eng/(night-sky|AuroraPreview)/|src/Groundwork\.Rendering(?:\.D3D12)?/|tests/Groundwork\.Rendering(?:\.D3D12)?\.Tests/|src/Groundwork\.Voxels/(PlanetOpticalEnvelope|VolumeOptical|VolumeEditOverlay|VolumeMeshPlan|VolumeStreaming)|tests/Groundwork\.Voxels\.Tests/(PlanetOpticalEnvelope|VolumeOptical|VolumeStreamingFineSelection)|Directory\.Build\..+|Directory\.Packages\.props$|global\.json$|NuGet\.Config$)'
        'validate-solid-core' = '^(\.github/workflows/windows-ci\.yml$|src/Groundwork\.Voxels/|tests/Groundwork\.Voxels\.Tests/|benchmarks/Groundwork\.LooseBodyPrototype/|Directory\.Build\..+|Directory\.Packages\.props$|global\.json$|NuGet\.Config$)'
        'validate-synchronous-batch' = '^(\.github/workflows/windows-ci\.yml$|src/Groundwork\.(Core|Jobs|Voxels)/|tests/Groundwork\.(Core|Jobs|Voxels)\.Tests/|benchmarks/Groundwork\.LooseBodyPrototype/|Directory\.Build\..+|Directory\.Packages\.props$|global\.json$|NuGet\.Config$)'
    }
    $flags = [ordered]@{ 'validate-core' = -not ($editorialOnly -or $e0Only) }
    foreach ($entry in $patterns.GetEnumerator()) { $flags[$entry.Key] = [bool]($paths -match $entry.Value) }
    $flags['validate-e0'] = $flags['validate-orbit'] -or $e0Only
    $selected = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $broad = $paths.Count -eq 0
    $reason = if ($broad) { 'empty-diff' } else { 'dependency-closure' }
    if (-not $editorialOnly -and -not $e0Only) {
        foreach ($path in $paths) {
            if ($path -match '^(AGENTS\.md|README\.md|docs/.*\.md|tests/README\.md|benchmarks/README\.md|\.github/.*\.md)$') { continue }
            if ($path -match '^(Directory\.|global\.json$|NuGet\.Config$|Groundwork\.slnx$|\.gitattributes$|\.editorconfig$|\.github/)' -or
                $path -match '(^/|(^|/)\.\.(/|$)|[\r\n])') {
                $broad = $true; $reason = 'shared-or-ci-input'; continue
            }
            $owners = @($Graph.Projects.Keys | Where-Object { $path.StartsWith((Split-Path -Parent $_).Replace('\', '/') + '/', [StringComparison]::Ordinal) })
            $linkedOwners = @($Graph.Projects.Keys | Where-Object { $Graph.Projects[$_].Linked -contains $path })
            foreach ($project in @($owners) + @($linkedOwners)) { [void]$selected.Add($project) }
            if ($owners.Count -eq 0 -and $linkedOwners.Count -eq 0) {
                $broad = $true; $reason = 'unknown-or-deleted-project'
            }
        }
        do {
            $changed = $false
            foreach ($project in $Graph.Projects.Keys) {
                if (-not $selected.Contains($project) -and @($Graph.Projects[$project].References | Where-Object { $selected.Contains($_) }).Count -gt 0) {
                    [void]$selected.Add($project); $changed = $true
                }
            }
        } while ($changed)
        $selection = @($selected)
        $gates = @{
            'validate-audio' = 'Groundwork\.(Audio|Platform\.Windows)(\.Tests)?/'
            'validate-cooker' = 'eng/StaticGlbCooker/'
            'validate-aggregate' = 'Groundwork\.AggregatePrototype/'
            'validate-solver' = 'Groundwork\.(Physics\.Bepu|SolverPrototype)(\.Tests)?/'
            'validate-orbit' = 'Groundwork\.Rendering(\.D3D12)?(\.Tests)?/|eng/AuroraPreview/'
            'validate-solid-core' = 'Groundwork\.(Voxels|LooseBodyPrototype)(\.Tests)?/'
            'validate-synchronous-batch' = 'Groundwork\.(Jobs|LooseBodyPrototype)(\.Tests)?/'
        }
        foreach ($entry in $gates.GetEnumerator()) { $flags[$entry.Key] = $flags[$entry.Key] -or [bool]($selection -match $entry.Value) }
        $flags['validate-e0'] = $flags['validate-e0'] -or $flags['validate-orbit']
        if ($broad) {
            foreach ($project in $Graph.Projects.Keys) { [void]$selected.Add($project) }
            foreach ($key in @($flags.Keys)) { $flags[$key] = $true }
        }
    }
    if ($e0Only) { $flags['validate-orbit'] = $false; $reason = 'isolated-e0' }
    if ($editorialOnly) { $reason = 'editorial-only' }
    # Build every enabled ordinary validation target in one graph before running it.
    $required = @{
        'validate-core' = @('tests/Groundwork.Core.Tests/Groundwork.Core.Tests.csproj')
        'validate-audio' = @('tests/Groundwork.Audio.Tests/Groundwork.Audio.Tests.csproj', 'tests/Groundwork.Platform.Windows.Tests/Groundwork.Platform.Windows.Tests.csproj')
        'validate-cooker' = @('eng/StaticGlbCooker/StaticGlbCooker.csproj', 'tests/Groundwork.Rendering.Tests/Groundwork.Rendering.Tests.csproj')
        'validate-aggregate' = @('tests/Groundwork.Voxels.Tests/Groundwork.Voxels.Tests.csproj', 'benchmarks/Groundwork.AggregatePrototype/Groundwork.AggregatePrototype.csproj')
        'validate-solver' = @('tests/Groundwork.Physics.Bepu.Tests/Groundwork.Physics.Bepu.Tests.csproj', 'tests/Groundwork.Voxels.Tests/Groundwork.Voxels.Tests.csproj', 'benchmarks/Groundwork.SolverPrototype/Groundwork.SolverPrototype.csproj')
        'validate-orbit' = @('tests/Groundwork.Rendering.Tests/Groundwork.Rendering.Tests.csproj', 'tests/Groundwork.Rendering.D3D12.Tests/Groundwork.Rendering.D3D12.Tests.csproj', 'tests/Groundwork.Voxels.Tests/Groundwork.Voxels.Tests.csproj', 'eng/AuroraPreview/AuroraPreview.csproj')
        'validate-e0' = @('tests/Groundwork.Rendering.D3D12.Tests/Groundwork.Rendering.D3D12.Tests.csproj')
        'validate-solid-core' = @('tests/Groundwork.Voxels.Tests/Groundwork.Voxels.Tests.csproj', 'benchmarks/Groundwork.LooseBodyPrototype/Groundwork.LooseBodyPrototype.csproj')
        'validate-synchronous-batch' = @('tests/Groundwork.Jobs.Tests/Groundwork.Jobs.Tests.csproj', 'benchmarks/Groundwork.LooseBodyPrototype/Groundwork.LooseBodyPrototype.csproj', 'benchmarks/Groundwork.DensityIntervals.Benchmarks/Groundwork.DensityIntervals.Benchmarks.csproj')
    }
    foreach ($key in $required.Keys) {
        if ($flags[$key]) {
            foreach ($project in $required[$key]) {
                if (-not $Graph.Projects.Contains($project)) { throw "Missing required CI project: $project" }
                [void]$selected.Add($project)
            }
        }
    }
    $projectPaths = @($selected | Sort-Object)
    $outputs = [ordered]@{ projects = $projectPaths -join '|' }
    foreach ($key in $flags.Keys) { $outputs[$key] = $flags[$key].ToString().ToLowerInvariant() }
    $outputs['selection-reason'] = $reason
    [pscustomobject]@{ Projects = $projectPaths; Flags = $flags; Outputs = $outputs; Reason = $reason }
}

Export-ModuleMember -Function Get-CiProjectGraph, Get-ValidationScope
