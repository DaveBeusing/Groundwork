param([Parameter(Mandatory)][string]$PackageCacheRoot)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$packages = @(
    @{ Id = 'BepuPhysics'; Bytes = 397930; Sha256 = '483AFD4C1EE4ED3FB5B185E5DF97C0CD5DF7B46D84506620C03A8DF3CB504A3A' },
    @{ Id = 'BepuUtilities'; Bytes = 131322; Sha256 = '66811243C211F68700C3C4196E74461E476069A79B54312341DD1A87ACD777A6' }
)
foreach ($package in $packages) {
    $directory = Join-Path $PackageCacheRoot ($package.Id.ToLowerInvariant() + '/2.4.0')
    $archive = Join-Path $directory ($package.Id.ToLowerInvariant() + '.2.4.0.nupkg')
    if ((Get-Item -LiteralPath $archive).Length -ne $package.Bytes) {
        throw "Restored $($package.Id) has an unexpected archive size."
    }
    if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -cne $package.Sha256) {
        throw "Restored $($package.Id) differs from the reviewed 2.4.0 package."
    }
    & dotnet nuget verify $archive --all
    if ($LASTEXITCODE -ne 0) { throw "$($package.Id) NuGet signature verification failed." }
    $assembly = 'lib/net6.0/' + $package.Id + '.dll'
    $zip = [IO.Compression.ZipFile]::OpenRead($archive)
    try {
        $entry = $zip.GetEntry($assembly)
        if ($null -eq $entry) { throw "Verified archive lacks $assembly" }
        $stream = $entry.Open()
        try { $embedded = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) }
        finally { $stream.Dispose() }
        if ((Get-Item -LiteralPath (Join-Path $directory $assembly)).Length -ne $entry.Length) {
            throw "Expanded $($package.Id) assembly has an unexpected size."
        }
        if ((Get-FileHash -LiteralPath (Join-Path $directory $assembly) -Algorithm SHA256).Hash -cne $embedded) {
            throw "Expanded $($package.Id) assembly differs from the verified package."
        }
    } finally { $zip.Dispose() }
}
Write-Host 'PASS: exact BEPU archives, repository signatures and expanded runtime assemblies verified.'
