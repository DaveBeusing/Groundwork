#Requires -Version 7.0
<#
.SYNOPSIS
Synchronize the cross-repository milestones defined in docs/roadmap.md.
.DESCRIPTION
Dry run by default. -Apply creates missing milestones and assigns currently open
issues using the authenticated GitHub CLI. Existing different assignments and
closed milestones are never overwritten. No issue is closed or reopened.
#>
[CmdletBinding()]
param([switch]$Apply)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
[Console]::InputEncoding = [System.Text.UTF8Encoding]::new($false)
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
$OutputEncoding = [System.Text.UTF8Encoding]::new($false)
if (-not (Get-Command gh -ErrorAction SilentlyContinue)) {
    throw 'Install and authenticate GitHub CLI (gh) before running this script.'
}

function Invoke-GhJson {
    param([Parameter(Mandatory)][string[]]$Arguments, [hashtable]$Body)
    if ($null -ne $Body) {
        # ASCII JSON escapes preserve non-ASCII titles across native argument/code-page boundaries.
        $json = ConvertTo-Json -InputObject $Body -Compress -EscapeHandling EscapeNonAscii
        $response = $json | & gh @Arguments --input -
    } else {
        $response = & gh @Arguments
    }
    if ($LASTEXITCODE -ne 0) {
        throw "GitHub CLI failed: gh $($Arguments -join ' ')"
    }
    $decoded = ConvertFrom-Json -InputObject ($response -join [Environment]::NewLine) -NoEnumerate
    return ,$decoded
}

$roadmap = Get-Content -LiteralPath (Join-Path $PSScriptRoot '../docs/roadmap.md') -Raw -Encoding utf8
$repos = @('Groundwork', 'wyu')
$milestones = @(
    foreach ($line in ($roadmap -split '\r?\n')) {
        if ($line -notmatch '^\|\s*(M0[1-8]) · [^|]+\|') { continue }
        $columns = $line -split '\|'
        if ($columns.Count -ne 8) { throw "Invalid milestone table row: $line" }
        $title = $columns[1].Trim()
        $assignments = @{}
        for ($i = 0; $i -lt $repos.Count; $i++) {
            $repo = $repos[$i]
            $cell = $columns[3 + $i].Trim()
            $numbers = @(
                foreach ($match in [regex]::Matches($cell, '\[#(?<label>\d+)\]\(https://github\.com/DaveBeusing/(?<repo>Groundwork|wyu)/issues/(?<number>\d+)\)')) {
                    if ($match.Groups['repo'].Value -cne $repo -or $match.Groups['label'].Value -ne $match.Groups['number'].Value) {
                        throw "Invalid issue reference in $title / $repo"
                    }
                    [int]$match.Groups['number'].Value
                }
            )
            if ($cell -ne '—' -and ($numbers.Count -eq 0 -or ($cell -replace '\[#\d+\]\(https://github\.com/DaveBeusing/(Groundwork|wyu)/issues/\d+\)', '' -replace '[,\s]', '') -ne '')) {
                throw "Unrecognized issue reference in $title / $repo"
            }
            $assignments[$repo] = $numbers
        }
        [pscustomobject]@{ Title = $title; Assignments = $assignments }
    }
)
if ($milestones.Count -ne 8 -or ($milestones.Title | Sort-Object -Unique).Count -ne 8) {
    throw 'Expected exactly eight distinct roadmap milestones.'
}
$ids = @($milestones | ForEach-Object { $_.Title.Substring(0, 3) } | Sort-Object -Unique)
if (($ids -join ',') -ne 'M01,M02,M03,M04,M05,M06,M07,M08') { throw 'Invalid milestone identifiers.' }

# Preflight both repositories before any write.
$plan = @(
    foreach ($repo in $repos) {
        $fullName = "DaveBeusing/$repo"
        $allNumbers = @($milestones | ForEach-Object { $_.Assignments[$repo] })
        if ($allNumbers.Count -ne @($allNumbers | Sort-Object -Unique).Count) {
            throw "Duplicate primary issue assignment in $fullName."
        }
        $pages = Invoke-GhJson @('api', '--paginate', '--slurp', "repos/$fullName/milestones?state=all&per_page=100")
        $existing = @(foreach ($page in $pages) { foreach ($item in $page) { $item } })
        foreach ($entry in $milestones) {
            $prefix = $entry.Title.Substring(0, 3)
            $sameId = @($existing | Where-Object { $_.title -match ('^' + [regex]::Escape($prefix) + '(?![0-9A-Za-z])') })
            $matches = @($sameId | Where-Object { $_.title -ceq $entry.Title })
            if ($sameId.Count -ne $matches.Count) {
                $conflicts = ($sameId.title -join '; ')
                throw "Existing milestone ID $prefix has a different title in ${fullName}: $conflicts. Rename the existing milestone to '$($entry.Title)' in GitHub and rerun. No duplicate is created."
            }
            if ($matches.Count -gt 1) { throw "Duplicate existing milestone: $fullName / $($entry.Title)" }
            $number = $null
            $state = 'missing'
            if ($matches.Count -eq 1) {
                $number = [int]$matches[0].number
                $state = $matches[0].state
            }
            $pending = @(
                foreach ($issueNumber in $entry.Assignments[$repo]) {
                    $issue = Invoke-GhJson @('api', "repos/$fullName/issues/$issueNumber")
                    if ($issue.PSObject.Properties['pull_request']) { throw "Expected an issue, not a PR: $fullName#$issueNumber" }
                    if ($issue.state -ne 'open') {
                        Write-Host "Skip non-open issue $fullName#$issueNumber"
                        continue
                    }
                    if ($state -eq 'closed') { throw "Closed milestone cannot receive open issues: $fullName / $($entry.Title)" }
                    if ($null -ne $issue.milestone) {
                        if ($null -eq $number -or [int]$issue.milestone.number -ne $number) {
                            throw "Conflicting existing milestone on $fullName#$issueNumber; resolve explicitly."
                        }
                        continue
                    }
                    $issueNumber
                }
            )
            [pscustomobject]@{ Repo = $fullName; Title = $entry.Title; Number = $number; State = $state; Pending = $pending }
        }
    }
)
$plan | Select-Object Repo, Title, State, @{Name='Assign'; Expression={$_.Pending.Count}} | Format-Table -AutoSize
if (-not $Apply) {
    Write-Host 'Dry run only. Repeat with -Apply to create missing milestones and assign open issues.'
    return
}

foreach ($item in $plan) {
    $base = "repos/$($item.Repo)"
    $number = $item.Number
    if ($null -eq $number) {
        $description = "Cross-repository delivery milestone. Central roadmap and acceptance gates: https://github.com/DaveBeusing/Groundwork/blob/master/docs/roadmap.md"
        $created = Invoke-GhJson -Arguments @('api', '--method', 'POST', "$base/milestones") -Body @{ title = $item.Title; description = $description; state = 'open' }
        if ($created.title -cne $item.Title -or $created.state -ne 'open' -or [int]$created.number -le 0) {
            throw "Unexpected milestone creation response for $($item.Repo): expected '$($item.Title)', received '$($created.title)', state '$($created.state)', number '$($created.number)'. Inspect the existing milestone before retrying."
        }
        $number = [int]$created.number
        Write-Host "Created $($item.Repo) milestone $number - $($item.Title)"
    }
    foreach ($issueNumber in $item.Pending) {
        # Refresh before each assignment to avoid overwriting changes since preflight.
        $issue = Invoke-GhJson @('api', "$base/issues/$issueNumber")
        if ($issue.state -ne 'open') { Write-Host "Skip non-open issue $($item.Repo)#$issueNumber"; continue }
        if ($null -ne $issue.milestone) {
            if ([int]$issue.milestone.number -eq $number) { continue }
            throw "Concurrent milestone assignment on $($item.Repo)#$issueNumber; resolve explicitly."
        }
        $updated = Invoke-GhJson -Arguments @('api', '--method', 'PATCH', "$base/issues/$issueNumber") -Body @{ milestone = [int]$number }
        if ($null -eq $updated.milestone -or [int]$updated.milestone.number -ne $number) {
            throw "Assignment not confirmed for $($item.Repo)#$issueNumber."
        }
        Write-Host "Assigned $($item.Repo)#$issueNumber to $($item.Title)"
    }
}
Write-Host 'Synchronization completed. Re-run without -Apply to verify remaining work.'
