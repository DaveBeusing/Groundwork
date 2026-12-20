# Pure evidence readers: dot-sourcing never starts a build, test or native process.
function ConvertFrom-ReferenceTrx([xml] $Document) {
    $nodes = @($Document.SelectNodes("//*[local-name()='Counters']"))
    if ($nodes.Count -ne 1) { throw 'Expected exactly one TRX counter record.' }
    $values = [ordered]@{}
    foreach ($name in 'total', 'executed', 'passed', 'failed', 'error', 'timeout', 'inconclusive', 'notExecuted') {
        $raw = $nodes[0].GetAttribute($name)
        if ($raw -notmatch '^\d+$') { throw "Invalid TRX counter $name." }
        $values[$name] = [int]$raw
    }
    foreach ($name in 'aborted', 'pending', 'inProgress', 'notRunnable', 'passedButRunAborted', 'disconnected', 'warning', 'completed') {
        $raw = $nodes[0].GetAttribute($name)
        if ($raw -ne '' -and $raw -notmatch '^\d+$') { throw "Invalid TRX counter $name." }
        $values[$name] = if ($raw -eq '') { 0 } else { [int]$raw }
    }
    $results = @($Document.SelectNodes("//*[local-name()='UnitTestResult']"))
    [pscustomobject]@{
        Total = $values.total; Executed = $values.executed; Passed = $values.passed
        Failed = $values.failed; Errors = $values.error; Timeouts = $values.timeout
        Inconclusive = $values.inconclusive; NotExecuted = $values.notExecuted
        Aborted = $values.aborted; Pending = $values.pending; InProgress = $values.inProgress
        NotRunnable = $values.notRunnable; PassedButRunAborted = $values.passedButRunAborted
        Disconnected = $values.disconnected; Warning = $values.warning; Completed = $values.completed
        Outcomes = @($results | ForEach-Object { [ordered]@{ test = $_.GetAttribute('testName'); outcome = $_.GetAttribute('outcome'); duration = $_.GetAttribute('duration') } })
        StdOut = (@($Document.SelectNodes("//*[local-name()='StdOut']") | ForEach-Object { $_.get_InnerText() }) | Where-Object { $_ }) -join "`n"
    }
}

function Get-ReferenceTestStatus([int] $ExitCode, $Trx) {
    if ($ExitCode -ne 0 -or $Trx.Failed -gt 0 -or $Trx.Errors -gt 0 -or $Trx.Timeouts -gt 0 -or
        $Trx.Aborted -gt 0 -or $Trx.PassedButRunAborted -gt 0 -or $Trx.Disconnected -gt 0 -or
        @($Trx.Outcomes | Where-Object { $_.outcome -in 'Failed', 'Error', 'Timeout', 'Aborted' }).Count -gt 0) { return 'FAILED' }
    if ($Trx.Total -le 0 -or $Trx.Passed -ne $Trx.Total -or $Trx.Executed -ne $Trx.Total -or
        $Trx.Inconclusive -ne 0 -or $Trx.NotExecuted -ne 0 -or $Trx.Outcomes.Count -ne $Trx.Total -or
        $Trx.Pending -ne 0 -or $Trx.InProgress -ne 0 -or $Trx.NotRunnable -ne 0 -or $Trx.Warning -ne 0 -or $Trx.Completed -ne 0 -or
        @($Trx.Outcomes | Where-Object { $_.outcome -ne 'Passed' }).Count -gt 0) { return 'INCOMPLETE' }
    'PASSED'
}

function Get-ReferenceBatchExitCode([string[]] $SelectedStatuses) {
    if ($SelectedStatuses.Count -eq 0 -or @($SelectedStatuses | Where-Object { $_ -ne 'COMPLETED' }).Count -gt 0) { return 1 }
    0
}

function Get-ReferenceSectionStatus([string[]] $Statuses) {
    if ($Statuses -contains 'FAILED') { return 'FAILED' }
    if ($Statuses.Count -eq 0 -or @($Statuses | Where-Object { $_ -ne 'PASSED' }).Count -gt 0) { return 'INCOMPLETE' }
    'COMPLETED'
}

function Read-ReferenceSelection([string] $Text) {
    $matches = [regex]::Matches($Text, 'PROP SELECTION: instances=(\d+); samples=(\d+); p50Us=([0-9]+(?:[.,][0-9]+)?); p99Us=([0-9]+(?:[.,][0-9]+)?)(?=;|\s|$)')
    $rows = @($matches | ForEach-Object { $_.Value } | Sort-Object -Unique)
    if ($rows.Count -ne 1) { return $null }
    $m = [regex]::Match($rows[0], 'instances=(\d+); samples=(\d+); p50Us=([^;]+); p99Us=(.+)')
    $p50 = [double]::Parse($m.Groups[3].Value.Replace(',', '.'), [Globalization.CultureInfo]::InvariantCulture)
    $p99 = [double]::Parse($m.Groups[4].Value.Replace(',', '.'), [Globalization.CultureInfo]::InvariantCulture)
    if ($m.Groups[1].Value -ne '52001' -or $m.Groups[2].Value -ne '2000' -or
        ![double]::IsFinite($p50) -or ![double]::IsFinite($p99) -or $p50 -gt $p99) { return $null }
    [pscustomobject]@{ p50Us = $p50; p99Us = $p99 }
}

function Test-ReferenceConeViews([object[]] $Views) {
    # These are the four fixed source fixture eyes, formatted with invariant or comma decimal separators.
    $expected = @('0,0,4', '2.2,1.6,3.1', '-1.3,-2.4,2.6', '0.3,0.2,2.2')
    if ($Views.Count -ne 8) { return $false }
    foreach ($adapter in 'warp', 'hardware') {
        $rows = @($Views | Where-Object { $_.adapter -eq $adapter })
        if ($rows.Count -ne 4) { return $false }
        $eyes = @($rows | ForEach-Object { $_.eye } | Sort-Object -Unique)
        if ($eyes.Count -ne 4 -or @($expected | Where-Object { $_ -notin $eyes }).Count -ne 0) { return $false }
        if (@($rows | Where-Object { $_.backFacingGroups -lt 0 -or $_.trianglesHorizonOnly -le 0 -or
            $_.trianglesWithCone -lt 0 -or $_.trianglesWithCone -gt $_.trianglesHorizonOnly }).Count -gt 0) { return $false }
    }
    $true
}
