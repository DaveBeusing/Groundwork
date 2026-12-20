#Requires -Version 7.2
<#
.SYNOPSIS
Runs the pending reference-workstation measurements for #116, #211, #114 and #212 in one unattended pass.

.DESCRIPTION
See benchmarks/guides/ReferenceBatch.md. Every section builds once per source tree, alternates baseline and
candidate processes, keeps raw output, and writes summary.json/summary.md plus a SHA-256 manifest. A failed
section is recorded and the remaining sections still run. Limits and assertions are the existing ones; this
script only collects evidence and never relabels a diagnostic result as qualification.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $OutputDirectory,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{40}$')][string] $ExpectedCommit,
    # Fleet, Density, Props, Orbit; comma-separated also works with pwsh -File.
    [string[]] $Section = @('Fleet', 'Density', 'Props', 'Orbit'),
    [ValidatePattern('^[0-9a-f]{40}$')][string] $FleetBaseline = 'a7dc7cbd22b021beea42bd5291ec724c624d04a0',
    [ValidatePattern('^[0-9a-f]{40}$')][string] $DensityBaseline = '42016a136b5030c4c901a271bfcf65e971d9baa7',
    [ValidatePattern('^[0-9a-f]{40}$')][string] $PropBaseline = '8f74bd72b58460c12121a3b18c865ed87b6cb2c7',
    [ValidateRange(1, 10)][int] $FleetPairs = 3,
    [ValidateRange(1, 10)][int] $DensityPairs = 5,
    [ValidateRange(1, 1000)][int] $DensityIterations = 100,
    [ValidateRange(0, 20)][int] $DensityWarmup = 2,
    [ValidateRange(1, 10)][int] $PropPairs = 5,
    [ValidateRange(1, 240)][int] $ProcessTimeoutMinutes = 30,
    # Diagnostic smoke of the harness only: the fleet runs --diagnostic instead of the 5 x 10,000-tick protocol.
    [switch] $FleetDiagnosticOnly
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$scriptStarted = [DateTimeOffset]::UtcNow
$Section = @($Section | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })
foreach ($name in $Section) { if ($name -notin 'Fleet', 'Density', 'Props', 'Orbit') { throw "Unknown section '$name'." } }
$root = (& git -C $PSScriptRoot rev-parse --show-toplevel).Trim()
if ($LASTEXITCODE -ne 0) { throw 'Run from a Groundwork checkout.' }
$out = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $out) { throw "Use a new output directory: $out" }
$rootFull = [IO.Path]::GetFullPath($root).TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
if ($out.StartsWith($rootFull, [StringComparison]::OrdinalIgnoreCase)) { throw 'Keep the output directory outside the checkout.' }
$head = (& git -C $root rev-parse HEAD).Trim()
if ($head -ne $ExpectedCommit) { throw "HEAD $head does not match the expected commit $ExpectedCommit." }
if (& git -C $root status --porcelain --untracked-files=no) { throw 'The checkout has tracked changes; use a clean checkout.' }
$nativeSections = @($Section | Where-Object { $_ -in 'Props', 'Orbit' })
if ($nativeSections.Count -gt 0 -and !$IsWindows) { throw "Sections $($nativeSections -join ', ') need Windows with D3D12." }
foreach ($baseline in $FleetBaseline, $DensityBaseline, $PropBaseline) {
    & git -C $root merge-base --is-ancestor $baseline $head
    if ($LASTEXITCODE -ne 0) { throw "Baseline $baseline is not an ancestor of $head." }
}
if ($FleetBaseline -eq $head -or $DensityBaseline -eq $head -or $PropBaseline -eq $head) { throw 'A baseline equals the candidate.' }

New-Item -ItemType Directory -Path $out | Out-Null
foreach ($name in 'logs', 'build', 'src', 'fleet', 'density', 'props', 'orbit') { New-Item -ItemType Directory -Path (Join-Path $out $name) | Out-Null }
$timeout = [TimeSpan]::FromMinutes($ProcessTimeoutMinutes)
$sections = [ordered]@{}
$worktrees = [Collections.Generic.List[string]]::new()
$builds = @{}
# Newer SDK analyzers flag CA1869 in the benchmark programs (also on master). Warnings only; code generation is unchanged.
$benchmarkBuild = @('-p:TreatWarningsAsErrors=false')

function Write-Step([string] $Text) { Write-Host ("[{0:HH:mm:ss}] {1}" -f [DateTime]::Now, $Text) }

function Invoke-Logged {
    param([string] $Name, [string] $FilePath, [string[]] $Arguments, [string] $WorkingDirectory = $root,
        [hashtable] $Environment = @{}, [switch] $AllowFailure)
    $log = Join-Path $out "logs/$Name.log"
    $start = [Diagnostics.ProcessStartInfo]::new($FilePath)
    foreach ($argument in $Arguments) { $start.ArgumentList.Add($argument) }
    $start.WorkingDirectory = $WorkingDirectory
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.UseShellExecute = $false
    $start.Environment['DOTNET_CLI_TELEMETRY_OPTOUT'] = '1'
    $start.Environment['DOTNET_NOLOGO'] = '1'
    foreach ($key in $Environment.Keys) { $start.Environment[$key] = [string]$Environment[$key] }
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $process = [Diagnostics.Process]::Start($start)
    $stdout = $process.StandardOutput.ReadToEndAsync()
    $stderr = $process.StandardError.ReadToEndAsync()
    $timedOut = !$process.WaitForExit([int]$timeout.TotalMilliseconds)
    if ($timedOut) { $process.Kill($true); $process.WaitForExit() }
    $process.WaitForExit()
    $text = "# $FilePath $($Arguments -join ' ')`n# cwd=$WorkingDirectory exit=$(if ($timedOut) { 'TIMEOUT' } else { $process.ExitCode }) seconds=$([Math]::Round($watch.Elapsed.TotalSeconds, 1))`n" +
        $stdout.GetAwaiter().GetResult() + "`n# stderr`n" + $stderr.GetAwaiter().GetResult()
    [IO.File]::WriteAllText($log, $text)
    $result = [pscustomobject]@{ ExitCode = if ($timedOut) { -1 } else { $process.ExitCode }; TimedOut = $timedOut; Log = $log; Text = $text
        Seconds = $watch.Elapsed.TotalSeconds }
    if (!$AllowFailure -and $result.ExitCode -ne 0) { throw "$Name failed (exit $($result.ExitCode)); see $log" }
    $result
}

function Get-Quantile([double[]] $Values, [double] $Fraction) {
    $ordered = [double[]]$Values.Clone(); [Array]::Sort($ordered)
    $ordered[[int][Math]::Ceiling($ordered.Length * $Fraction) - 1]
}

function Get-Tree([string] $Commit) {
    if ($Commit -eq $head) { return $root }
    $path = Join-Path $out "src/$($Commit.Substring(0, 12))"
    if (!(Test-Path -LiteralPath $path)) {
        Invoke-Logged "worktree-$($Commit.Substring(0, 12))" git @('-C', $root, 'worktree', 'add', '--detach', $path, $Commit) | Out-Null
        $worktrees.Add($path)
        if ((& git -C $path rev-parse HEAD).Trim() -ne $Commit) { throw "Worktree $path is not at $Commit." }
    }
    $path
}

# Builds a project once per tree and artifacts path; returns the output directory of the built assembly.
function Build-Once([string] $Commit, [string] $Project, [string] $Key, [string[]] $Extra = @()) {
    $id = "$Key-$($Commit.Substring(0, 12))"
    if ($builds.ContainsKey($id)) { return $builds[$id] }
    $tree = Get-Tree $Commit
    $artifacts = Join-Path $out "build/$id"
    Invoke-Logged "build-$id" dotnet (@('build', (Join-Path $tree $Project), '-c', 'Release', '-p:RestoreLockedMode=true',
        "-p:ArtifactsPath=$artifacts") + $Extra) -WorkingDirectory $tree | Out-Null
    $name = [IO.Path]::GetFileNameWithoutExtension($Project) + '.dll'
    $dll = Get-ChildItem -LiteralPath (Join-Path $artifacts 'bin') -Recurse -Filter $name | Where-Object { $_.FullName -match '[\\/]release[\\/]' } | Select-Object -First 1
    if ($null -eq $dll) { throw "Built $name not found under $artifacts." }
    $builds[$id] = [pscustomobject]@{ Tree = $tree; Artifacts = $artifacts; Dll = $dll.FullName; Project = (Join-Path $tree $Project) }
    $builds[$id]
}

function Read-Trx([string] $Directory) {
    $files = @(Get-ChildItem -LiteralPath $Directory -Filter *.trx -Recurse)
    if ($files.Count -ne 1) { throw "Expected one TRX in $Directory, found $($files.Count)." }
    [xml]$trx = Get-Content -LiteralPath $files[0].FullName -Raw
    $counters = $trx.SelectSingleNode("//*[local-name()='Counters']")
    if ($null -eq $counters) { throw "No result counters in $($files[0].FullName)." }
    $results = @($trx.SelectNodes("//*[local-name()='UnitTestResult']"))
    [pscustomobject]@{
        Path = $files[0].FullName
        Total = [int]$counters.GetAttribute('total'); Executed = [int]$counters.GetAttribute('executed')
        Passed = [int]$counters.GetAttribute('passed'); Failed = [int]$counters.GetAttribute('failed') + [int]$counters.GetAttribute('error') + [int]$counters.GetAttribute('timeout')
        Inconclusive = [int]$counters.GetAttribute('inconclusive'); NotExecuted = [int]$counters.GetAttribute('notExecuted')
        Outcomes = @($results | ForEach-Object { [ordered]@{ test = $_.GetAttribute('testName'); outcome = $_.GetAttribute('outcome'); duration = $_.GetAttribute('duration') } })
        StdOut = (@($trx.SelectNodes("//*[local-name()='StdOut']") | ForEach-Object { $_.InnerText }) | Where-Object { $_ }) -join "`n"
    }
}

function Invoke-Tests([string] $Name, $Build, [string] $Filter, [hashtable] $Environment = @{}, [string] $Directory) {
    $results = Join-Path $Directory $Name
    $run = Invoke-Logged "test-$Name" dotnet @('test', $Build.Project, '-c', 'Release', '--no-build', '--no-restore',
        "-p:ArtifactsPath=$($Build.Artifacts)", '--filter', $Filter, '--results-directory', $results,
        '--logger', "trx;LogFileName=$Name.trx", '--logger', 'console;verbosity=detailed') -WorkingDirectory $Build.Tree `
        -Environment $Environment -AllowFailure
    $trx = Read-Trx $results
    [pscustomobject]@{ Name = $Name; ExitCode = $run.ExitCode; Seconds = [Math]::Round($run.Seconds, 1); Trx = $trx
        Status = if ($run.ExitCode -eq 0 -and $trx.Failed -eq 0 -and $trx.Executed -gt 0) { 'PASSED' } else { 'FAILED' } }
}

function Invoke-Section([string] $Name, [string] $Issue, [scriptblock] $Body) {
    if ($Name -notin $Section) { $sections[$Name] = [ordered]@{ issue = $Issue; status = 'NOT RUN'; reason = 'Section not selected.' }; return }
    Write-Step "$Name ($Issue)"
    $watch = [Diagnostics.Stopwatch]::StartNew()
    try { $result = & $Body; $result['issue'] = $Issue }
    catch { $result = [ordered]@{ issue = $Issue; status = 'FAILED'; error = $_.Exception.Message } ; Write-Warning "$Name failed: $($_.Exception.Message)" }
    $result['minutes'] = [Math]::Round($watch.Elapsed.TotalMinutes, 1)
    $sections[$Name] = $result
    Write-Step "$Name -> $($result.status)"
}

# Alternating order: odd pairs start with the baseline, even pairs with the candidate.
function Get-PairOrder([int] $Pair) { if ($Pair % 2 -eq 1) { 'baseline', 'candidate' } else { 'candidate', 'baseline' } }

# ---------------------------------------------------------------- environment
Write-Step "Candidate $head; output $out"
$environment = [ordered]@{
    schema = 'groundwork-reference-batch-v1'; candidate = $head; started = $scriptStarted.ToString('o')
    baselines = [ordered]@{ fleet = $FleetBaseline; density = $DensityBaseline; props = $PropBaseline }
    sections = $Section; fleetPairs = $FleetPairs; densityPairs = $DensityPairs; densityIterations = $DensityIterations
    densityWarmup = $DensityWarmup; propPairs = $PropPairs; fleetDiagnosticOnly = [bool]$FleetDiagnosticOnly
    benchmarkBuildProperties = $benchmarkBuild
    scriptSha256 = (Get-FileHash -LiteralPath $PSCommandPath -Algorithm SHA256).Hash
    machine = [Environment]::MachineName; os = [Runtime.InteropServices.RuntimeInformation]::OSDescription
    processors = [Environment]::ProcessorCount; powershell = $PSVersionTable.PSVersion.ToString()
    dotnetSdk = (& dotnet --version).Trim(); referenceHost = [bool]$IsWindows
}
if ($IsWindows) {
    $environment['cpu'] = @(Get-CimInstance Win32_Processor | ForEach-Object { [ordered]@{ name = $_.Name.Trim(); cores = $_.NumberOfCores; threads = $_.NumberOfLogicalProcessors; maxMHz = $_.MaxClockSpeed } })
    $environment['memoryBytes'] = (Get-CimInstance Win32_ComputerSystem).TotalPhysicalMemory
    $environment['gpus'] = @(Get-CimInstance Win32_VideoController | ForEach-Object { [ordered]@{ name = $_.Name; driver = $_.DriverVersion; driverDate = [string]$_.DriverDate } })
    $environment['powerScheme'] = (& powercfg /getactivescheme) -join ' '
}
& dotnet --info > (Join-Path $out 'logs/dotnet-info.txt')
$environment | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $out 'environment.json') -Encoding utf8

try {
    # ------------------------------------------------------------ #116 fleet
    Invoke-Section 'Fleet' '#116' {
        $project = 'benchmarks/Groundwork.LooseBodyPrototype/Groundwork.LooseBodyPrototype.csproj'
        $arms = @{ baseline = Build-Once $FleetBaseline $project 'fleet' $benchmarkBuild; candidate = Build-Once $head $project 'fleet' $benchmarkBuild }
        $verify = @{}
        foreach ($arm in 'baseline', 'candidate') {
            $report = Join-Path $out "fleet/verify-$arm/report.json"
            Invoke-Logged "fleet-verify-$arm" dotnet @($arms[$arm].Dll, '--verify-only', '--output', $report) -WorkingDirectory $arms[$arm].Tree | Out-Null
            $verify[$arm] = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
        }
        $verifyJson = @{}
        # Deterministic replay identity only; collision identities and cache metadata are per-process.
        foreach ($arm in 'baseline', 'candidate') {
            $verifyJson[$arm] = @($verify[$arm].verification | ForEach-Object { "$($_.scenario):$($_.hash):$($_.repeatHash):$($_.totalHeldBodyTicks)" }) -join ';'
        }
        $rows = [Collections.Generic.List[object]]::new()
        $finalHashes = @{}
        for ($pair = 1; $pair -le $FleetPairs; $pair++) {
            foreach ($arm in Get-PairOrder $pair) {
                $report = Join-Path $out "fleet/pair-$pair-$arm/report.json"
                $arguments = @($arms[$arm].Dll) + $(if ($FleetDiagnosticOnly) { @('--diagnostic') } else { @() }) + @('--output', $report)
                Invoke-Logged "fleet-pair-$pair-$arm" dotnet $arguments -WorkingDirectory $arms[$arm].Tree | Out-Null
                $json = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
                foreach ($m in $json.measurements) {
                    $finalHashes["$arm/$($m.scenario)"] = @($finalHashes["$arm/$($m.scenario)"]) + @($m.finalSnapshotHashes) | Where-Object { $_ } | Sort-Object -Unique
                    $rows.Add([ordered]@{ pair = $pair; arm = $arm; scenario = $m.scenario
                        stepP95Ms = $m.totalStepNanoseconds.p95 / 1e6; stepP99Ms = $m.totalStepNanoseconds.p99 / 1e6
                        prepareP50Ms = $m.physicsPrepareNanoseconds.p50 / 1e6; prepareP95Ms = $m.physicsPrepareNanoseconds.p95 / 1e6
                        repetitionStatus = @($m.perRepetition | ForEach-Object { $_.timingStatus }) -join ','
                        timingGate = $m.gates.timing; zeroPrepareAllocation = $m.gates.zeroPhysicsPrepareAllocation
                        heldBodyTicks = $m.heldBodyTicks })
                }
            }
        }
        $identical = $verifyJson.baseline -eq $verifyJson.candidate
        foreach ($scenario in @($rows | ForEach-Object { $_.scenario } | Sort-Object -Unique)) {
            $identical = $identical -and ((@($finalHashes["baseline/$scenario"]) -join ',') -eq (@($finalHashes["candidate/$scenario"]) -join ','))
        }
        $candidateRows = @($rows | Where-Object { $_.arm -eq 'candidate' })
        $gate = if ($FleetDiagnosticOnly) { 'NOT RUN (diagnostic smoke)' }
            elseif (@($candidateRows | Where-Object { $_.timingGate -ne 'PASSED' }).Count -eq 0) { 'PASSED' } else { 'NO-GO' }
        $medians = [ordered]@{}
        foreach ($group in @($rows | Group-Object { "$($_.arm)/$($_.scenario)" })) {
            $medians[$group.Name] = [ordered]@{ stepP95Ms = Get-Quantile @($group.Group | ForEach-Object { $_.stepP95Ms }) .5
                stepP99Ms = Get-Quantile @($group.Group | ForEach-Object { $_.stepP99Ms }) .5
                prepareP95Ms = Get-Quantile @($group.Group | ForEach-Object { $_.prepareP95Ms }) .5 }
        }
        $slope = $medians['candidate/mixed-lod-slope-wall']
        [ordered]@{ status = if ($identical) { 'COMPLETED' } else { 'FAILED' }
            headline = "timing gate $gate; candidate slope/wall step p95/p99 $([Math]::Round($slope.stepP95Ms, 3))/$([Math]::Round($slope.stepP99Ms, 3)) ms (median over pairs)"
            medianOverPairs = $medians
            resultsIdentical = $identical; verifyHashes = $verifyJson.candidate; timingGateCandidate = $gate; limits = 'full step p95 <= 1 ms and p99 <= 2 ms in every repetition'
            rows = $rows.ToArray() }
    }

    # ------------------------------------------------------------ #211 density
    Invoke-Section 'Density' '#211' {
        $project = 'benchmarks/Groundwork.DensityIntervals.Benchmarks/Groundwork.DensityIntervals.Benchmarks.csproj'
        $baselineTree = Get-Tree $DensityBaseline
        # Same harness source for both arms; only the referenced engine tree differs (see the harness README).
        $arms = @{ baseline = Build-Once $head $project 'density-base' ($benchmarkBuild + @("-p:GroundworkRoot=$baselineTree"))
            candidate = Build-Once $head $project 'density' $benchmarkBuild }
        $comparison = Join-Path $out 'density/comparison'
        for ($pair = 1; $pair -le $DensityPairs; $pair++) {
            foreach ($arm in Get-PairOrder $pair) {
                $folder = if ($arm -eq 'baseline') { 'master' } else { 'candidate' }
                $sha = if ($arm -eq 'baseline') { $DensityBaseline } else { $head }
                Invoke-Logged "density-pair-$pair-$arm" dotnet @($arms[$arm].Dll, '--label', "$folder-$sha", '--iterations', $DensityIterations,
                    '--warmup', $DensityWarmup, '--output', (Join-Path $comparison "pair-$pair-$folder")) | Out-Null
            }
        }
        $python = @(if (Get-Command py -ErrorAction SilentlyContinue) { @('py', '-3') } elseif (Get-Command python3 -ErrorAction SilentlyContinue) { @('python3') } else { @('python') })
        $compare = Invoke-Logged 'density-compare' $python[0] (@($python | Select-Object -Skip 1) + @('-I',
            (Join-Path $root 'benchmarks/Groundwork.DensityIntervals.Benchmarks/Compare.py'), $comparison, '--pairs', $DensityPairs)) -AllowFailure
        if ($compare.ExitCode -ne 0) { return [ordered]@{ status = 'FAILED'; error = "Compare.py rejected the runs; see $($compare.Log)" } }
        $paired = @(Import-Csv -LiteralPath (Join-Path $comparison 'paired-p95.csv'))
        $brick = @($paired | Where-Object { $_.metric -eq 'brick_ms' } | ForEach-Object { [double]$_.candidate_delta_percent })
        $total = @($paired | Where-Object { $_.metric -eq 'total_ms' } | ForEach-Object { [double]$_.candidate_delta_percent })
        $met = @($brick | Where-Object { $_ -gt -10 }).Count -eq 0
        [ordered]@{ status = 'COMPLETED'; outputsIdentical = $true
            headline = "cold-brick p95 per pair $(($brick | ForEach-Object { '{0:F1} %' -f $_ }) -join ', '); proposed 10 % threshold $(if ($met) { 'met' } else { 'not met' })"
            brickP95DeltaPercentPerPair = $brick; totalP95DeltaPercentPerPair = $total
            proposedThreshold = 'cold-brick p95 at least 10 % lower in every pair (proposal, not an approved limit)'
            proposedThresholdMet = $met
            note = 'Portable cohort on reference hardware. The installed R09 movement/first-edit/recovery comparison stays a separate WYU step.' }
    }

    # ------------------------------------------------------------ #114 props
    Invoke-Section 'Props' '#114' {
        $project = 'tests/Groundwork.Rendering.D3D12.Tests/Groundwork.Rendering.D3D12.Tests.csproj'
        $arms = @{ baseline = Build-Once $PropBaseline $project 'd3d12'; candidate = Build-Once $head $project 'd3d12' }
        $directory = Join-Path $out 'props'
        $selection = [Collections.Generic.List[object]]::new()
        $filter = 'FullyQualifiedName=Groundwork.Rendering.D3D12.Tests.PropSelectionPerformanceTests.LargeMeasuredSelectionPreservesIndependentTotalOrderAndWarmAllocationBound'
        for ($pair = 1; $pair -le $PropPairs; $pair++) {
            foreach ($arm in Get-PairOrder $pair) {
                $run = Invoke-Tests "selection-$pair-$arm" $arms[$arm] $filter @{} $directory
                $match = [regex]::Match($run.Trx.StdOut + (Get-Content -LiteralPath (Join-Path $out "logs/test-selection-$pair-$arm.log") -Raw),
                    'PROP SELECTION: instances=(\d+); samples=(\d+); p50Us=([0-9]+(?:[.,][0-9]+)?); p99Us=([0-9]+(?:[.,][0-9]+)?)')
                $selection.Add([ordered]@{ pair = $pair; arm = $arm; status = $run.Status
                    p50Us = if ($match.Success) { [double]::Parse($match.Groups[3].Value.Replace(',', '.'), [Globalization.CultureInfo]::InvariantCulture) } else { $null }
                    p99Us = if ($match.Success) { [double]::Parse($match.Groups[4].Value.Replace(',', '.'), [Globalization.CultureInfo]::InvariantCulture) } else { $null } })
            }
        }
        # Balanced fresh-process cold controls (12 cases, the 8 December order).
        $cases = @(('00-original', 'original'), ('01-existing', 'existing'), ('02-C0', 'C0'), ('03-C1', 'C1'), ('04-W0', 'W0'), ('05-W1', 'W1'),
            ('06-W1', 'W1'), ('07-W0', 'W0'), ('08-C1', 'C1'), ('09-C0', 'C0'), ('10-existing', 'existing'), ('11-original', 'original'))
        $methods = @{ original = 'WarpMeasurementsPreservePixelsAndRetireCoherentBoundedSamples'
            existing = 'WarpAllocationTraceMatchesRetiredWholeScopesAndPreservesPixels' }
        $cold = foreach ($case in $cases) {
            $method = if ($methods.ContainsKey($case[1])) { $methods[$case[1]] } else { 'WarpMatchedColdOwnerCounterControl' }
            $variables = @{ GW_COLD_CASE_ID = $case[0] }
            if ($case[1] -match '^[CW][01]$') { $variables['GW_PROP_COLD_CONTROL'] = $case[1] }
            $run = Invoke-Tests "cold-$($case[0])" $arms.candidate "FullyQualifiedName=Groundwork.Rendering.D3D12.Tests.PropMeasurementNativeTests.$method" $variables $directory
            [ordered]@{ case = $case[0]; method = $method; status = $run.Status; seconds = $run.Seconds }
        }
        $native = Invoke-Tests 'prop-native' $arms.candidate 'FullyQualifiedName~Prop&FullyQualifiedName~Hardware' @{} $directory
        $portable = Invoke-Tests 'prop-portable' (Build-Once $head 'tests/Groundwork.Rendering.Tests/Groundwork.Rendering.Tests.csproj' 'rendering') `
            'FullyQualifiedName~PropVisibilityPlaneMaskTests|FullyQualifiedName~PropCellAdmissionTests' @{} $directory
        $p99 = @{}
        foreach ($arm in 'baseline', 'candidate') { $values = @($selection | Where-Object { $_.arm -eq $arm -and $null -ne $_.p99Us } | ForEach-Object { $_.p99Us }); $p99[$arm] = $values }
        $coldPassed = @($cold | Where-Object { $_.status -eq 'PASSED' }).Count
        $ok = $coldPassed -eq 12 -and $native.Status -eq 'PASSED' -and $portable.Status -eq 'PASSED' -and
            @($selection | Where-Object { $_.status -ne 'PASSED' }).Count -eq 0
        $medianP99 = [ordered]@{ baseline = if ($p99.baseline.Count) { Get-Quantile $p99.baseline .5 } else { $null }
            candidate = if ($p99.candidate.Count) { Get-Quantile $p99.candidate .5 } else { $null } }
        [ordered]@{ status = if ($ok) { 'COMPLETED' } else { 'FAILED' }
            headline = "selection p99 median $($medianP99.baseline) -> $($medianP99.candidate) us; cold controls $coldPassed/12; native hardware $($native.Status)"
            selection = $selection.ToArray()
            selectionMedianP99Us = $medianP99
            selectionNote = '52,001 instances, selection only (no native recording); the 500 us WP16 CPU p99 gate covers the full installed route and is not decided here.'
            coldControls = "$coldPassed/12 passed"; coldCases = @($cold)
            nativeHardware = [ordered]@{ status = $native.Status; passed = $native.Trx.Passed; failed = $native.Trx.Failed; inconclusive = $native.Trx.Inconclusive }
            portable = [ordered]@{ status = $portable.Status; passed = $portable.Trx.Passed; failed = $portable.Trx.Failed } }
    }

    # ------------------------------------------------------------ #212 orbit
    Invoke-Section 'Orbit' '#212' {
        $directory = Join-Path $out 'orbit'
        $d3d12 = Build-Once $head 'tests/Groundwork.Rendering.D3D12.Tests/Groundwork.Rendering.D3D12.Tests.csproj' 'd3d12'
        $portable = Invoke-Tests 'orbit-portable' (Build-Once $head 'tests/Groundwork.Rendering.Tests/Groundwork.Rendering.Tests.csproj' 'rendering') `
            'FullyQualifiedName~OrbitalNormalConeTests|FullyQualifiedName~OrbitalHorizonTests|FullyQualifiedName~FixedOrbitalRegionTests' @{} $directory
        $cone = Invoke-Tests 'orbit-normal-cone-native' $d3d12 'FullyQualifiedName~NativeOrbitalCaptureNormalCone' @{} $directory
        $native = Invoke-Tests 'orbit-native' $d3d12 ('FullyQualifiedName~NativeOrbitalCaptureBindsActualDraws|FullyQualifiedName~FixedOrbitalVisibilityPolicyTests|' +
            'FullyQualifiedName~OrbitalProofSuppression|FullyQualifiedName~FixedOrbitKeepsSkyAndMarker') @{} $directory
        $views = foreach ($line in ($cone.Trx.StdOut + (Get-Content -LiteralPath (Join-Path $out 'logs/test-orbit-normal-cone-native.log') -Raw)) -split "`n") {
            $m = [regex]::Match($line, 'NORMAL CONE NATIVE adapter=(\w+); eye=\(([^)]*)\); backFacing=(\d+); submittedTrianglesPlain=(\d+); submittedTrianglesCone=(\d+)')
            if ($m.Success) { "$($m.Groups[1].Value)|$($m.Groups[2].Value)|$($m.Groups[3].Value)|$($m.Groups[4].Value)|$($m.Groups[5].Value)" }
        }
        $views = @($views | Where-Object { $_ } | Sort-Object -Unique | ForEach-Object {
            $p = $_ -split '\|'
            [ordered]@{ adapter = $p[0]; eye = $p[1]; backFacingGroups = [int]$p[2]; trianglesHorizonOnly = [long]$p[3]; trianglesWithCone = [long]$p[4]
                reductionPercent = if ([long]$p[3]) { [Math]::Round(100 * (1 - [double]$p[4] / [double]$p[3]), 2) } else { 0 } } })
        $ok = $portable.Status -eq 'PASSED' -and $cone.Status -eq 'PASSED' -and $native.Status -eq 'PASSED'
        $hardware = @($views | Where-Object { $_.adapter -eq 'hardware' })
        [ordered]@{ status = if ($ok) { 'COMPLETED' } else { 'FAILED' }
            headline = "normal-cone native $($cone.Status); hardware triangle reduction vs horizon-only $(($hardware | ForEach-Object { '{0} %' -f $_.reductionPercent }) -join ', ')"
            portable = [ordered]@{ status = $portable.Status; passed = $portable.Trx.Passed; failed = $portable.Trx.Failed }
            normalConeNative = [ordered]@{ status = $cone.Status; passed = $cone.Trx.Passed; failed = $cone.Trx.Failed; views = $views }
            orbitalNative = [ordered]@{ status = $native.Status; passed = $native.Trx.Passed; failed = $native.Trx.Failed; inconclusive = $native.Trx.Inconclusive }
            note = 'Native pixel/depth parity and conservative rejection on WARP and the hardware adapter. The installed 1080p A/B/A/C with CPU/GPU p95/p99 stays a separate WYU step.' }
    }
}
finally {
    foreach ($path in $worktrees) { & git -C $root worktree remove --force $path 2>$null | Out-Null }
    & git -C $root worktree prune | Out-Null
    $summary = [ordered]@{ schema = 'groundwork-reference-batch-summary-v1'; candidate = $head
        started = $scriptStarted.ToString('o'); finished = [DateTimeOffset]::UtcNow.ToString('o'); sections = $sections
        qualification = 'Collected evidence only. No limit, assertion or activation changes; installed WYU comparisons are separate.' }
    $summary | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath (Join-Path $out 'summary.json') -Encoding utf8
    $md = [Text.StringBuilder]::new()
    [void]$md.AppendLine("# Reference batch $($head.Substring(0, 7))`n")
    [void]$md.AppendLine("| Section | Issue | Status | Result | Minutes |`n| --- | --- | --- | --- | --- |")
    foreach ($key in $sections.Keys) {
        $s = $sections[$key]
        $text = if ($s.Contains('headline')) { $s.headline } elseif ($s.Contains('error')) { $s.error } elseif ($s.Contains('reason')) { $s.reason } else { '' }
        [void]$md.AppendLine("| $key | $($s.issue) | $($s.status) | $($text -replace '\|', '/') | $(if ($s.Contains('minutes')) { $s.minutes } else { '' }) |")
    }
    [void]$md.AppendLine("`nDetails: summary.json. Environment: environment.json. Hashes: sha256-manifest.json.")
    Set-Content -LiteralPath (Join-Path $out 'summary.md') -Value $md.ToString() -Encoding utf8
    $manifest = Get-ChildItem -LiteralPath $out -Recurse -File |
        Where-Object { $_.FullName -notmatch '[\\/](build|src)[\\/]' -and $_.Name -ne 'sha256-manifest.json' } |
        ForEach-Object { [ordered]@{ path = [IO.Path]::GetRelativePath($out, $_.FullName); sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash } }
    @($manifest) | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath (Join-Path $out 'sha256-manifest.json') -Encoding utf8
    Write-Step "Done. Summary: $(Join-Path $out 'summary.md')"
    Get-Content -LiteralPath (Join-Path $out 'summary.md') | Write-Host
}
