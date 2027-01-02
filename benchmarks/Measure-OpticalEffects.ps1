[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $OutputDirectory,
    [ValidateRange(1, 10)][int] $Runs = 3,
    [ValidateRange(2, 48)][int] $Frames = 24,
    [string] $MachineLabel = 'local-workstation',
    [switch] $StableClock
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = Split-Path -Parent $PSScriptRoot
$target = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $target) { throw 'Use a new output directory.' }
if ($StableClock) {
    # Direct3D removes the device of a process that asks for the stable clock without developer mode.
    $unlock = Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\AppModelUnlock' -ErrorAction SilentlyContinue
    if ($null -eq $unlock -or $unlock.PSObject.Properties.Name -notcontains 'AllowDevelopmentWithoutDevLicense' -or
        $unlock.AllowDevelopmentWithoutDevLicense -ne 1) { throw 'The stable clock needs the developer mode of Windows.' }
}
$project = 'tests/Groundwork.Rendering.D3D12.Tests/Groundwork.Rendering.D3D12.Tests.csproj'
$environmentBefore = @{}
foreach ($name in 'GROUNDWORK_OPTICAL_TIMING_OUTPUT', 'GROUNDWORK_OPTICAL_TIMING_FRAMES', 'GROUNDWORK_OPTICAL_TIMING_STABLE_CLOCK') {
    $environmentBefore[$name] = [Environment]::GetEnvironmentVariable($name)
}

function Get-Median([double[]] $Values) {
    [Array]::Sort($Values)
    $Values[[int][Math]::Ceiling(0.50 * $Values.Length) - 1]
}

Push-Location -LiteralPath $root
try {
    $commit = git rev-parse HEAD
    if ($LASTEXITCODE -ne 0) { throw 'Could not identify the source commit.' }
    $dirty = @(git status --porcelain)
    if ($LASTEXITCODE -ne 0) { throw 'Could not inspect source status.' }
    New-Item -ItemType Directory -Path $target | Out-Null
    [ordered]@{
        schema = 1
        machineLabel = $MachineLabel
        sourceCommit = $commit
        sourceModified = $dirty.Count -ne 0
        windows = [Environment]::OSVersion.Version.ToString()
        runs = $Runs
        framesPerEffect = $Frames
        stableClock = [bool] $StableClock
    } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $target 'metadata.json') -Encoding utf8
    dotnet restore $project --locked-mode *> (Join-Path $target 'restore.log')
    if ($LASTEXITCODE -ne 0) { throw "Locked restore failed. See $target/restore.log." }
    dotnet build $project -c Release --no-restore --nologo -p:ContinuousIntegrationBuild=true *> (Join-Path $target 'build.log')
    if ($LASTEXITCODE -ne 0) { throw "Release build failed. See $target/build.log." }

    $env:GROUNDWORK_OPTICAL_TIMING_FRAMES = $Frames.ToString([System.Globalization.CultureInfo]::InvariantCulture)
    $env:GROUNDWORK_OPTICAL_TIMING_STABLE_CLOCK = if ($StableClock) { '1' } else { '0' }
    $rows = [Collections.Generic.List[object]]::new()
    $adapterKey = $null
    for ($run = 1; $run -le $Runs; $run++) {
        $raw = Join-Path $target "run-$run.json"
        $log = Join-Path $target "run-$run.log"
        $env:GROUNDWORK_OPTICAL_TIMING_OUTPUT = $raw
        dotnet test $project -c Release --no-build --no-restore --nologo --filter 'FullyQualifiedName~OpticalEffectGpuTimings' *> $log
        if ($LASTEXITCODE -ne 0) { throw "Run $run failed. See $log." }
        if (-not (Test-Path -LiteralPath $raw)) { throw "Run $run wrote no observation. See $log." }
        $observation = Get-Content -LiteralPath $raw -Raw | ConvertFrom-Json
        if ($observation.schema -ne 1 -or $observation.adapterKind -ne 'hardware' -or $observation.frames -ne $Frames -or
            $observation.debugLayerAndDred) { throw "Run $run is not a hardware observation with $Frames frames." }
        if ($observation.stableClock -ne [bool] $StableClock) { throw "Run $run used another clock setting." }
        $currentKey = $observation.adapter | ConvertTo-Json -Compress
        if ($null -eq $adapterKey) { $adapterKey = $currentKey }
        elseif ($adapterKey -cne $currentKey) { throw "The adapter or driver changed in run $run." }
        foreach ($timing in $observation.timings) {
            if ($timing.Width -ne 1920 -or $timing.Height -ne 1080) { throw "Run $run did not measure 1920x1080." }
            $rows.Add($timing)
        }
        Write-Host "Collected run $run of $Runs."
    }

    $summary = @($rows | Group-Object View, Effect | ForEach-Object {
        $first = $_.Group[0]
        [pscustomobject]@{
            view = $first.View
            effect = $first.Effect
            medianUs = Get-Median @($_.Group.MedianMicroseconds)
            p95Us = Get-Median @($_.Group.P95Microseconds)
            aboveAirUs = if ($first.View -like 'world-*') { Get-Median @($_.Group.MedianAboveAirMicroseconds) } else { $null }
            noiseUs = Get-Median @($_.Group.MedianCloudPasses.NoiseMicroseconds)
            traceUs = Get-Median @($_.Group.MedianCloudPasses.TraceMicroseconds)
            resolveUs = Get-Median @($_.Group.MedianCloudPasses.ResolveMicroseconds)
            compositeUs = Get-Median @($_.Group.MedianCloudPasses.CompositeMicroseconds)
            rainUs = Get-Median @($_.Group.MedianRainMicroseconds)
            lightningUs = Get-Median @($_.Group.MedianLightningMicroseconds)
            smokeUs = Get-Median @($_.Group.MedianSmokeMicroseconds)
            particlesUs = Get-Median @($_.Group.MedianParticlesMicroseconds)
            plumesUs = Get-Median @($_.Group.MedianPlumesMicroseconds)
            waterUs = Get-Median @($_.Group.MedianWaterMicroseconds)
            terrainUs = Get-Median @($_.Group.MedianTerrainMicroseconds)
            occlusionUs = Get-Median @($_.Group.MedianOcclusionMicroseconds)
            temporalUs = Get-Median @($_.Group.MedianTemporalMicroseconds)
            cloudShadowUs = Get-Median @($_.Group.MedianCloudShadowMicroseconds)
            imageUs = Get-Median @($_.Group.MedianImageMicroseconds)
            bouncedLightUs = Get-Median @($_.Group.MedianBouncedLightMicroseconds)
            lampShadowUs = Get-Median @($_.Group.MedianLampShadowMicroseconds)
        }
    })
    [ordered]@{ schema = 1; stableClock = [bool] $StableClock; adapter = $adapterKey | ConvertFrom-Json; timings = $summary } | ConvertTo-Json -Depth 6 |
        Set-Content -LiteralPath (Join-Path $target 'summary.json') -Encoding utf8
    $summary | Format-Table
}
finally {
    foreach ($name in $environmentBefore.Keys) {
        [Environment]::SetEnvironmentVariable($name, $environmentBefore[$name])
    }
    Pop-Location
}
