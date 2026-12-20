#Requires -Version 7.2
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot 'ReferenceBatchEvidence.ps1')
$script:controls = 0
function Check($Expected, $Actual) {
    if ($Expected -cne $Actual) { throw "Expected '$Expected', got '$Actual'." }
    $script:controls++
}
function Fixture([string] $Counters = 'total="1" executed="1" passed="1" failed="0" error="0" timeout="0" inconclusive="0" notExecuted="0"', [string] $Outcome = 'Passed') {
    ConvertFrom-ReferenceTrx ([xml]"<TestRun><ResultSummary><Counters $Counters/></ResultSummary><Results><UnitTestResult testName='test' outcome='$Outcome' duration='00:00:01'/></Results><Output><StdOut>retained</StdOut></Output></TestRun>")
}
$good = Fixture
$extended = Fixture -Counters 'total="1" executed="1" passed="1" failed="0" error="0" timeout="0" inconclusive="0" notExecuted="0" aborted="1" pending="2" inProgress="3" notRunnable="4" passedButRunAborted="5" disconnected="6" warning="7" completed="8"'
$value = 0
foreach ($property in 'Aborted', 'Pending', 'InProgress', 'NotRunnable', 'PassedButRunAborted', 'Disconnected', 'Warning', 'Completed') {
    Check (++$value) $extended.$property
}
Check 'PASSED' (Get-ReferenceTestStatus 0 $good)
Check 'FAILED' (Get-ReferenceTestStatus 1 $good)
Check 'retained' $good.StdOut
foreach ($property in 'Aborted', 'PassedButRunAborted', 'Disconnected') {
    $bad = Fixture
    $bad.$property = 1
    Check 'FAILED' (Get-ReferenceTestStatus 0 $bad)
}
foreach ($property in 'Pending', 'InProgress', 'NotRunnable', 'Warning', 'Completed') {
    $bad = Fixture
    $bad.$property = 1
    Check 'INCOMPLETE' (Get-ReferenceTestStatus 0 $bad)
}
Check 0 (Get-ReferenceBatchExitCode @('COMPLETED', 'COMPLETED'))
Check 1 (Get-ReferenceBatchExitCode @('COMPLETED', 'INCOMPLETE'))
Check 1 (Get-ReferenceBatchExitCode @('COMPLETED', 'FAILED'))
Check 1 (Get-ReferenceBatchExitCode @())
foreach ($name in 'failed', 'error', 'timeout') {
    $bad = Fixture
    $property = @{ failed = 'Failed'; error = 'Errors'; timeout = 'Timeouts' }[$name]
    $bad.$property = 1
    Check 'FAILED' (Get-ReferenceTestStatus 0 $bad)
}
foreach ($property in 'Total', 'Executed', 'Passed') {
    $bad = Fixture
    $bad.$property = 0
    Check 'INCOMPLETE' (Get-ReferenceTestStatus 0 $bad)
}
foreach ($property in 'Inconclusive', 'NotExecuted') {
    $bad = Fixture
    $bad.$property = 1
    Check 'INCOMPLETE' (Get-ReferenceTestStatus 0 $bad)
}
Check 'INCOMPLETE' (Get-ReferenceTestStatus 0 (Fixture -Outcome 'Inconclusive'))
Check 'FAILED' (Get-ReferenceTestStatus 0 (Fixture -Outcome 'Failed'))
foreach ($xml in '<TestRun/>', '<TestRun><Counters total="-1"/></TestRun>') {
    $rejected = $false
    try { ConvertFrom-ReferenceTrx ([xml]$xml) | Out-Null } catch { $rejected = $true }
    Check $true $rejected
}
Check 'COMPLETED' (Get-ReferenceSectionStatus @('PASSED', 'PASSED'))
Check 'INCOMPLETE' (Get-ReferenceSectionStatus @('PASSED', 'INCOMPLETE'))
Check 'FAILED' (Get-ReferenceSectionStatus @('FAILED', 'INCOMPLETE'))
Check 'INCOMPLETE' (Get-ReferenceSectionStatus @())
$line = 'PROP SELECTION: instances=52001; samples=2000; p50Us=1.5; p99Us=2.5; allocated=0;'
Check 1.5 (Read-ReferenceSelection $line).p50Us
Check 2.5 (Read-ReferenceSelection ($line.Replace('1.5', '1,5').Replace('2.5', '2,5'))).p99Us
Check 2.5 (Read-ReferenceSelection ($line + "`n" + $line)).p99Us
foreach ($text in '', ($line.Replace('p99Us=2.5', 'p99Us=NaN')), ($line.Replace('p50Us=1.5', 'p50Us=3.5')),
    ($line.Replace('52001', '1')), ($line.Replace('2000', '1')), ($line + "`n" + $line.Replace('2.5', '2.6'))) {
    Check $true ($null -eq (Read-ReferenceSelection $text))
}
$views = @(foreach ($adapter in 'warp', 'hardware') {
    foreach ($eye in '0,0,4', '2.2,1.6,3.1', '-1.3,-2.4,2.6', '0.3,0.2,2.2') {
        [pscustomobject]@{ adapter = $adapter; eye = $eye; backFacingGroups = 1; trianglesHorizonOnly = 100; trianglesWithCone = 90 }
    }
})
Check $true (Test-ReferenceConeViews $views)
Check $false (Test-ReferenceConeViews @())
Check $false (Test-ReferenceConeViews $views[0..6])
$views[7].eye = $views[6].eye
Check $false (Test-ReferenceConeViews $views)
$views[7].eye = '0.3,0.2,2.2'
$views[7].trianglesWithCone = 101
Check $false (Test-ReferenceConeViews $views)
Write-Host "PASSED: $script:controls offline reference-evidence controls; no child processes or native work."
