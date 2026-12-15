# Small synthetic archive fixtures exercise package identity policy; they are not usable engine packages.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$temporaryRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$fixture = Join-Path $temporaryRoot ('groundwork-solver-packages-' + [guid]::NewGuid().ToString('N'))
$packages = Join-Path $fixture 'packages'
New-Item -ItemType Directory -Path $packages -Force | Out-Null
$ids = @('Groundwork.Core','Groundwork.Platform.Windows','Groundwork.Simulation','Groundwork.Ecs','Groundwork.Jobs','Groundwork.Diagnostics','Groundwork.Rendering','Groundwork.Rendering.D3D12','Groundwork.Voxels','Groundwork.Persistence','Groundwork.Physics.Bepu','Groundwork.Audio')
$version = '0.1.0-dev.solver-fixture.1'
$commit = 'a' * 40
$producer = Join-Path $PSScriptRoot 'New-PackageManifest.ps1'
$stage = Join-Path $PSScriptRoot 'Stage-VerifiedPackages.ps1'
function Add-ArchiveText($Archive, [string]$Name, [string]$Text) {
    $writer = [IO.StreamWriter]::new($Archive.CreateEntry($Name).Open(), [Text.UTF8Encoding]::new($false))
    try { $writer.Write($Text) } finally { $writer.Dispose() }
}
function Save-Manifest($Value, [string]$Path) {
    [IO.File]::WriteAllText($Path, (ConvertTo-Json -InputObject $Value -Depth 8), [Text.UTF8Encoding]::new($false))
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
}
function Reject-Manifest([string]$Name, $Value, [string]$Source) {
    $path = Join-Path $fixture ($Name + '.json')
    $digest = Save-Manifest $Value $path
    $feed = Join-Path $fixture ($Name + '-feed')
    New-Item -ItemType Directory -Path $feed | Out-Null
    $rejected = $false
    try { & $stage -ManifestPath $path -PackageDirectory $Source -FeedDirectory $feed -ExpectedManifestSha256 $digest -ExpectedSourceCommit $commit }
    catch { $rejected = $true }
    if (-not $rejected) { throw "Invalid solver package graph accepted: $Name" }
    Write-Host "PASS: $Name rejected."
}
try {
    foreach ($id in $ids) {
        $archive = [IO.Compression.ZipFile]::Open((Join-Path $packages "$id.$version.nupkg"), [IO.Compression.ZipArchiveMode]::Create)
        try {
            $dependencies = if ($id -ceq 'Groundwork.Physics.Bepu') {
                '<dependencies><group targetFramework="net10.0"><dependency id="Groundwork.Core" version="0.1.0" /><dependency id="Groundwork.Voxels" version="0.1.0" /><dependency id="BepuPhysics" version="[2.4.0]" /><dependency id="BepuUtilities" version="[2.4.0]" /></group></dependencies>'
            } else { '' }
            Add-ArchiveText $archive "$id.nuspec" "<package><metadata><id>$id</id><version>$version</version>$dependencies</metadata></package>"
            if ($id -ceq 'Groundwork.Rendering.D3D12') { Add-ArchiveText $archive 'shader-provenance.json' '{}' }
            if ($id -ceq 'Groundwork.Physics.Bepu') {
                Add-ArchiveText $archive 'licenses/Bepu.LICENSE.txt' 'Synthetic fixture license placeholder'
                Add-ArchiveText $archive 'licenses/Bepu.PROVENANCE.txt' 'Synthetic fixture provenance placeholder'
            }
        } finally { $archive.Dispose() }
    }
    $manifestPath = Join-Path $fixture 'manifest.json'
    & $producer -PackageDirectory $packages -Version $version -SourceCommit $commit -BuildId 'solver-fixture.1' -OutputManifest $manifestPath
    $digest = (Get-FileHash -LiteralPath $manifestPath -Algorithm SHA256).Hash
    $feed = Join-Path $fixture 'feed'
    New-Item -ItemType Directory -Path $feed | Out-Null
    & $stage -ManifestPath $manifestPath -PackageDirectory $packages -FeedDirectory $feed -ExpectedManifestSha256 $digest -ExpectedSourceCommit $commit
    if (@(Get-ChildItem -LiteralPath $feed -Filter '*.nupkg' -Recurse -File).Count -ne 12) { throw 'Solver staging omitted a package.' }
    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    $unknown = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    $unknown.packages[-1].packageId = 'Groundwork.Unknown'
    Reject-Manifest 'unknown-final-package' $unknown $packages
    $duplicate = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    $duplicate.packages[-1].packageId = 'Groundwork.Core'
    Reject-Manifest 'duplicate-final-package' $duplicate $packages

    # Historical eleven-package archives retain their solver identity, without Audio.
    $previous = Join-Path $fixture 'previous-packages'
    New-Item -ItemType Directory -Path $previous | Out-Null
    foreach ($id in $ids[0..10]) { Copy-Item -LiteralPath (Join-Path $packages "$id.$version.nupkg") -Destination $previous }
    $previousManifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    $previousManifest.packages = @($previousManifest.packages | Where-Object packageId -CNE 'Groundwork.Audio')
    $previousPath = Join-Path $fixture 'previous.json'
    $previousDigest = Save-Manifest $previousManifest $previousPath
    $previousFeed = Join-Path $fixture 'previous-feed'
    New-Item -ItemType Directory -Path $previousFeed | Out-Null
    & $stage -ManifestPath $previousPath -PackageDirectory $previous -FeedDirectory $previousFeed -ExpectedManifestSha256 $previousDigest -ExpectedSourceCommit $commit
    Reject-Manifest 'unmanifested-extra-audio' $previousManifest $packages

    # Historical ten-package archives remain verifiable with their original authenticated manifest.
    $historical = Join-Path $fixture 'historical-packages'
    New-Item -ItemType Directory -Path $historical | Out-Null
    foreach ($id in $ids[0..9]) { Copy-Item -LiteralPath (Join-Path $packages "$id.$version.nupkg") -Destination $historical }
    $manifest.packages = @($manifest.packages | Where-Object { $_.packageId -cin $ids[0..9] })
    $historicalManifest = Join-Path $fixture 'historical.json'
    $historicalDigest = Save-Manifest $manifest $historicalManifest
    $historicalFeed = Join-Path $fixture 'historical-feed'
    New-Item -ItemType Directory -Path $historicalFeed | Out-Null
    & $stage -ManifestPath $historicalManifest -PackageDirectory $historical -FeedDirectory $historicalFeed -ExpectedManifestSha256 $historicalDigest -ExpectedSourceCommit $commit
    Reject-Manifest 'unmanifested-extra-solver' $manifest $packages

    $solverPath = Join-Path $packages "Groundwork.Physics.Bepu.$version.nupkg"
    $archive = [IO.Compression.ZipFile]::Open($solverPath, [IO.Compression.ZipArchiveMode]::Update)
    try { $archive.GetEntry('licenses/Bepu.PROVENANCE.txt').Delete() } finally { $archive.Dispose() }
    $rejected = $false
    try { & $producer -PackageDirectory $packages -Version $version -SourceCommit $commit -BuildId 'solver-fixture.2' -OutputManifest (Join-Path $fixture 'missing-license.json') }
    catch { $rejected = $true }
    if (-not $rejected) { throw 'Solver archive without provenance accepted.' }
    Write-Host 'PASS: solver metadata, 12-package graph, historical graph and negative cases.'
} finally {
    # Resolve and check the exact disposable directory before recursive removal.
    $resolved = [IO.Path]::GetFullPath($fixture)
    $prefix = [IO.Path]::TrimEndingDirectorySeparator($temporaryRoot) + [IO.Path]::DirectorySeparatorChar
    if (-not $resolved.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase) -or
        [IO.Path]::GetFileName($resolved) -notlike 'groundwork-solver-packages-*') { throw 'Unsafe fixture cleanup path.' }
    Remove-Item -LiteralPath $resolved -Recurse -Force -ErrorAction SilentlyContinue
}
