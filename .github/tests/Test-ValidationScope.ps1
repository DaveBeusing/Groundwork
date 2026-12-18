$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
Import-Module (Join-Path $root '.github/scripts/ValidationScope.psm1') -Force
$graph = Get-CiProjectGraph -RepositoryRoot $root
$checks = 0
function Check([bool] $Value, [string] $Message) {
    if (-not $Value) { throw $Message }
    $script:checks++
}
function Scope([string[]] $Paths) { Get-ValidationScope -Paths $Paths -RepositoryRoot $root -Graph $graph }
function AllGates($Scope, [string] $Label) {
    foreach ($key in $Scope.Flags.Keys) { Check $Scope.Flags[$key] "$Label omitted $key" }
}

$editorial = Scope @('README.md', 'AGENTS.md')
Check ($editorial.Projects.Count -eq 0) 'Editorial exception must not build projects.'
foreach ($key in $editorial.Flags.Keys) { Check (-not $editorial.Flags[$key]) "Editorial exception changed $key" }
$e0 = Scope @('tests/Groundwork.Rendering.D3D12.Tests/NativeSceneE0Tests.cs', 'README.md')
Check $e0.Flags['validate-e0'] 'Isolated E0 lost its required gate.'
Check (-not $e0.Flags['validate-orbit'] -and -not $e0.Flags['validate-core']) 'Isolated E0 exception changed.'
Check ($e0.Projects -contains 'tests/Groundwork.Rendering.D3D12.Tests/Groundwork.Rendering.D3D12.Tests.csproj') 'E0 project missing.'
AllGates (Scope @('src/Groundwork.Core/RuntimeContracts.cs')) 'Core reverse dependency closure'
foreach ($path in @('Directory.Build.props', 'Directory.Packages.props', 'global.json', 'NuGet.Config',
    'Groundwork.slnx', '.gitattributes', '.editorconfig', '.github/workflows/windows-ci.yml',
    '.github/scripts/ValidationScope.psm1', 'eng/Wp18.CollisionWork.props', 'eng/Build-D3D12Shaders.ps1',
    'new-root-input.xyz', 'tests/DeletedProject/DeletedProject.csproj', '../outside.cs')) {
    $scope = Scope @($path)
    AllGates $scope $path
    Check ($scope.Projects.Count -eq $graph.Projects.Count) "$path must select every project."
}
AllGates (Scope @()) 'Empty diff fail-safe'
AllGates (Scope @('README.md', '.github/new-helper.ps1')) 'Mixed editorial/unknown'
$linked = Scope @('tests/Groundwork.Core.Tests/CoreRuntimeFixture.cs')
foreach ($project in @('Groundwork.Core.Tests', 'Groundwork.Persistence.Tests', 'Groundwork.Voxels.Tests', 'Groundwork.Rendering.D3D12.Tests')) {
    Check ([bool]($linked.Projects -match "/$([regex]::Escape($project))\.csproj$")) "Linked fixture omitted $project"
}
$aggregate = Scope @('tests/Groundwork.Voxels.Tests/AggregateReplayHarness.cs')
Check ($aggregate.Projects -contains 'benchmarks/Groundwork.AggregatePrototype/Groundwork.AggregatePrototype.csproj') 'Linked aggregate harness omitted its executable consumer.'
$solver = Scope @('tests/Groundwork.Physics.Bepu.Tests/SolverReplayHarness.cs')
Check ($solver.Projects -contains 'benchmarks/Groundwork.SolverPrototype/Groundwork.SolverPrototype.csproj') 'Linked solver harness omitted its executable consumer.'
$rename = Scope @('src/Groundwork.Audio/OldName.cs', 'src/Groundwork.Rendering/NewName.cs')
Check ($rename.Flags['validate-audio'] -and $rename.Flags['validate-orbit']) 'Rename must retain both owners.'
$mixed = Scope @('tests/Groundwork.Rendering.D3D12.Tests/NativeSceneE0Tests.cs', 'src/Groundwork.Audio/PcmClip.cs')
Check ($mixed.Flags['validate-core'] -and $mixed.Flags['validate-audio'] -and $mixed.Flags['validate-orbit']) 'Mixed E0/runtime change incorrectly took isolated exception.'
$ordered = Scope @('src/Groundwork.Audio/PcmClip.cs', 'src/Groundwork.Rendering/RenderScene.cs')
$permuted = Scope @('src/Groundwork.Rendering/RenderScene.cs', 'src/Groundwork.Audio/PcmClip.cs', 'src/Groundwork.Audio/PcmClip.cs')
Check (($ordered.Projects -join '|') -ceq ($permuted.Projects -join '|')) 'Project selection is not deterministic.'
foreach ($key in $ordered.Flags.Keys) { Check ($ordered.Flags[$key] -eq $permuted.Flags[$key]) "Order/duplicates changed $key" }

# The old classifier is an independent, frozen coverage floor, not the new implementation.
# No configured gate selected for a tracked path may disappear after extraction.
$baseline = @(git -C $root show '42016a136b5030c4c901a271bfcf65e971d9baa7:.github/workflows/windows-ci.yml') -join "`n"
if ($LASTEXITCODE -ne 0) { throw 'Frozen CI baseline unavailable.' }
$oldPatterns = @{}
foreach ($name in 'Audio', 'Cooker', 'Aggregate', 'Solver', 'Orbit', 'SolidCore', 'SynchronousBatch') {
    $match = [regex]::Match($baseline, ('\$validate' + $name + ' = \[bool\]\(\$paths -match ''([^'']+)''\)'))
    Check $match.Success "Missing old predicate $name"
    $oldPatterns[$name] = $match.Groups[1].Value
}
$keys = @{ Audio='audio'; Cooker='cooker'; Aggregate='aggregate'; Solver='solver'; Orbit='orbit'; SolidCore='solid-core'; SynchronousBatch='synchronous-batch' }
$paths = @(git -C $root ls-tree -r --name-only 42016a136b5030c4c901a271bfcf65e971d9baa7)
if ($LASTEXITCODE -ne 0) { throw 'Cannot enumerate frozen inputs.' }
$e0Pattern = '^(tests/Groundwork\.Rendering\.D3D12\.Tests/NativeSceneE0[^/]*\.cs|docs/architecture/native-gpu-e0-profile\.md)$'
foreach ($path in $paths) {
    $scope = Scope @($path)
    $oldE0 = $path -match $e0Pattern
    foreach ($key in $oldPatterns.Keys) {
        $required = $path -match $oldPatterns[$key]
        if ($key -eq 'Orbit' -and $oldE0) { $required = $false }
        if ($required) { Check $scope.Flags[('validate-' + $keys[$key])] "Coverage regression: $path lost $key" }
    }
    if ($oldE0 -or $path -match $oldPatterns.Orbit) { Check $scope.Flags['validate-e0'] "Coverage regression: $path lost E0" }
    if ($path -notmatch '^(AGENTS\.md|README\.md)$' -and -not $oldE0) { Check $scope.Flags['validate-core'] "Coverage regression: $path lost Core" }
}
Write-Output "PASS: $checks scope assertions, all $($paths.Count) frozen tracked inputs preserve prior gates."
