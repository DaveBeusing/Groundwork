param(
 [Parameter(Mandatory)][string]$PackageDirectory,
 [Parameter(Mandatory)][string]$ManifestPath,
 [Parameter(Mandatory)][string]$ExpectedManifestSha256,
 [Parameter(Mandatory)][string]$ExpectedSourceCommit,
 [Parameter(Mandatory)][string]$Version
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$stage = Join-Path $PSScriptRoot 'Stage-VerifiedPackages.ps1'
$root = Join-Path ([System.IO.Path]::GetTempPath()) ('groundwork-consumer-' + [guid]::NewGuid().ToString('N'))
$feed = Join-Path $root 'feed'
$source = Join-Path $root 'consumer'
$cache = Join-Path $root 'cache'
New-Item -ItemType Directory -Force -Path $feed,$source,$cache | Out-Null
$oldCache = $env:NUGET_PACKAGES
function Assert-DisposableConsumerPath([string]$Path) {
 $temporary = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath([IO.Path]::GetTempPath())) + [IO.Path]::DirectorySeparatorChar
 $resolvedRoot = [IO.Path]::GetFullPath($root)
 $resolved = [IO.Path]::GetFullPath($Path)
 $prefix = [IO.Path]::TrimEndingDirectorySeparator($resolvedRoot) + [IO.Path]::DirectorySeparatorChar
 if (-not $resolvedRoot.StartsWith($temporary, [StringComparison]::OrdinalIgnoreCase) -or
     [IO.Path]::GetFileName($resolvedRoot) -notlike 'groundwork-consumer-*' -or
     ($resolved -ine $resolvedRoot -and -not $resolved.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase))) {
   throw 'Unsafe consumer cleanup path.'
 }
}
try {
 & $stage -ManifestPath $ManifestPath -PackageDirectory $PackageDirectory -FeedDirectory $feed -ExpectedManifestSha256 $ExpectedManifestSha256 -ExpectedSourceCommit $ExpectedSourceCommit
 $env:NUGET_PACKAGES = $cache
 $escapedFeed = [System.Security.SecurityElement]::Escape($feed)
 $provider = Test-Path -LiteralPath (Join-Path $feed 'groundwork.rendering.d3d12')
 $persistence = Test-Path -LiteralPath (Join-Path $feed 'groundwork.persistence')
 $solver = Test-Path -LiteralPath (Join-Path $feed 'groundwork.physics.bepu')
 $bindingSource = ''
 $bindingMapping = ''
 if ($provider -or $solver) {
   $bindingSource = '<add key="nuget.org" value="https://api.nuget.org/v3/index.json" />'
   $bindings = @()
   if ($provider) { $bindings += '<package pattern="TerraFX.Interop.Windows" />' }
   if ($solver) { $bindings += '<package pattern="BepuPhysics" /><package pattern="BepuUtilities" />' }
   $bindingMapping = '<packageSource key="nuget.org">' + ($bindings -join '') + '</packageSource>'
 }
 $config = @"
<?xml version="1.0" encoding="utf-8"?>
<configuration>
 <packageSources>
  <clear />
  <add key="verified-groundwork" value="$escapedFeed" />
  $bindingSource
 </packageSources>
 <packageSourceMapping>
  <clear />
  <packageSource key="verified-groundwork">
   <package pattern="Groundwork.*" />
  </packageSource>
  $bindingMapping
 </packageSourceMapping>
</configuration>
"@
 $nugetConfig = Join-Path $source 'NuGet.Config'
 [System.IO.File]::WriteAllText($nugetConfig,$config)
 $project = Join-Path $source 'Consumer.csproj'
 $renderingReference = ''
 $providerReference = ''
 $voxelsReference = ''
 $persistenceReference = ''
 $solverReference = ''
 $audioReference = ''
 $providerArchitecture = ''
 if (Test-Path -LiteralPath (Join-Path $feed 'groundwork.rendering')) {
   $renderingReference = "<PackageReference Include=`"Groundwork.Rendering`" Version=`"[$Version]`" />"
   $probe = 'public static class RendererPackageProbe { public static System.Type Contract => typeof(Groundwork.Rendering.IRenderer); }'
   [System.IO.File]::WriteAllText((Join-Path $source 'RendererPackageProbe.cs'),$probe)
 }
 if ($provider) {
   $providerReference = "<PackageReference Include=`"Groundwork.Rendering.D3D12`" Version=`"[$Version]`" />"
   $providerArchitecture = '<PlatformTarget>x64</PlatformTarget>'
   $probe = '[System.Runtime.Versioning.SupportedOSPlatform("windows10.0.22000")] public static class D3D12PackageProbe { public static System.Type Provider => typeof(Groundwork.Rendering.D3D12.D3D12Renderer); }'
   [System.IO.File]::WriteAllText((Join-Path $source 'D3D12PackageProbe.cs'),$probe)
 }
 if (Test-Path -LiteralPath (Join-Path $feed 'groundwork.voxels')) {
   if (-not $persistence) {
     $voxelsReference = "<PackageReference Include=`"Groundwork.Voxels`" Version=`"[$Version]`" />"
   }
   $probe = 'public static class VoxelPackageProbe { public static System.Type Snapshot => typeof(Groundwork.Voxels.ChunkSnapshot); }'
   [System.IO.File]::WriteAllText((Join-Path $source 'VoxelPackageProbe.cs'),$probe)
 }
 if ($persistence) {
   $persistenceReference = "<PackageReference Include=`"Groundwork.Persistence`" Version=`"[$Version]`" />"
   $probe = 'public static class PersistencePackageProbe { public static System.Type Codec => typeof(Groundwork.Persistence.SaveCodec); }'
   [System.IO.File]::WriteAllText((Join-Path $source 'PersistencePackageProbe.cs'),$probe)
 }
 if ($solver) {
   $solverReference = "<PackageReference Include=`"Groundwork.Physics.Bepu`" Version=`"[$Version]`" />"
   $probe = 'public static class SolverPackageProbe { public static System.Type Adapter => typeof(Groundwork.Physics.Bepu.SolverAdapter); }'
   [System.IO.File]::WriteAllText((Join-Path $source 'SolverPackageProbe.cs'),$probe)
 }
 if (Test-Path -LiteralPath (Join-Path $feed 'groundwork.audio')) {
   $audioReference = "<PackageReference Include=`"Groundwork.Audio`" Version=`"[$Version]`" />"
   $probe = 'public static class AudioPackageProbe { public static System.Type Mixer => typeof(Groundwork.Audio.SpatialAudioMixer); }'
   [System.IO.File]::WriteAllText((Join-Path $source 'AudioPackageProbe.cs'),$probe)
 }
 $projectText = @"
<Project Sdk="Microsoft.NET.Sdk">
 <PropertyGroup>
  <TargetFramework>net10.0-windows</TargetFramework>
  <RestorePackagesWithLockFile>true</RestorePackagesWithLockFile>
  $providerArchitecture
 </PropertyGroup>
 <ItemGroup>
  <PackageReference Include="Groundwork.Core" Version="[$Version]" />
  $renderingReference
  $providerReference
  $voxelsReference
  $persistenceReference
  $solverReference
  $audioReference
 </ItemGroup>
</Project>
"@
 [System.IO.File]::WriteAllText($project,$projectText)
 & dotnet restore $project --configfile $nugetConfig --force-evaluate
 if ($LASTEXITCODE -ne 0) { throw 'Isolated consumer restore failed.' }
 if (-not (Test-Path (Join-Path $source 'packages.lock.json'))) { throw 'Missing generated lockfile.' }
 & dotnet restore $project --configfile $nugetConfig --locked-mode
 if ($LASTEXITCODE -ne 0) { throw 'Locked restore failed.' }
 if ($provider) {
   & (Join-Path $PSScriptRoot 'Confirm-D3D12Binding.ps1') -PackagePath (Join-Path $cache 'terrafx.interop.windows/10.0.26100.6/terrafx.interop.windows.10.0.26100.6.nupkg')
 }
 if ($solver) {
   & (Join-Path $PSScriptRoot 'Confirm-BepuDependencies.ps1') -PackageCacheRoot $cache
 }
 & dotnet build $project -c Release --no-restore
 if ($LASTEXITCODE -ne 0) { throw 'Consumer build failed.' }
 [System.IO.File]::WriteAllText($project,$projectText.Replace("[$Version]",'[0.1.0-dev.0.0]'))
 & dotnet restore $project --configfile $nugetConfig --locked-mode
 if ($LASTEXITCODE -eq 0) { throw 'Stale lock was accepted.' }
 [System.IO.File]::WriteAllText($project,$projectText)
 Assert-DisposableConsumerPath $cache
 Remove-Item -LiteralPath $cache -Recurse -Force
 New-Item -ItemType Directory -Path $cache | Out-Null
 $empty = Join-Path $root 'empty'
 New-Item -ItemType Directory -Path $empty | Out-Null
 [System.IO.File]::WriteAllText($nugetConfig,$config.Replace($escapedFeed,[System.Security.SecurityElement]::Escape($empty)))
 & dotnet restore $project --configfile $nugetConfig --locked-mode --force-evaluate
 if ($LASTEXITCODE -eq 0) { throw 'Missing feed was accepted.' }
 $global:LASTEXITCODE = 0
 Write-Host 'PASS: isolated consumer, locked restore, stale lock and missing feed rejected.'
} finally {
 $env:NUGET_PACKAGES = $oldCache
 Assert-DisposableConsumerPath $root
 Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue
}
