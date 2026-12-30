# Usage: Invoke-CiDotnet test <project> -c Release --filter '<filter>'
# Run requires a quoted delimiter: Invoke-CiDotnet run --project <project> -c Release '--' --verify-only
Set-StrictMode -Version Latest
$script:DotnetCommand = 'dotnet'

function Invoke-CiNative([string[]] $Arguments) {
    & $script:DotnetCommand @Arguments
    $global:LASTEXITCODE = $LASTEXITCODE
}

function Get-CiHash([string] $Text) {
    [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($Text)))
}

function Resolve-CiProject([string] $Path) {
    if (Test-Path -LiteralPath $Path -PathType Container) {
        $files = @(Get-ChildItem -LiteralPath $Path -Filter '*.csproj' -File)
        if ($files.Count -ne 1) { return }
        $Path = $files[0].FullName
    }
    if (!(Test-Path -LiteralPath $Path -PathType Leaf) -or [IO.Path]::GetExtension($Path) -ne '.csproj') { return }
    (Resolve-Path -LiteralPath $Path).Path
}

function Write-CiEnvironmentChanges([string] $Root, $Entries) {
    # Private diagnostic fingerprints are never uploaded; logs contain names only.
    $base = if ($env:RUNNER_TEMP) { $env:RUNNER_TEMP } else { [IO.Path]::GetTempPath() }
    $identity = Get-CiHash "$Root`n$env:GITHUB_RUN_ID`n$env:GITHUB_RUN_ATTEMPT`n$env:GITHUB_JOB"
    $path = Join-Path $base ("groundwork-ci-builds/environment-$identity.json")
    $current = @{}
    foreach ($entry in $Entries) { $current[$entry.Name] = Get-CiHash $entry.Value }
    try {
        if (Test-Path -LiteralPath $path) {
            $previous = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json -AsHashtable
            $names = @(@($current.Keys) + @($previous.Keys) | Sort-Object -Unique)
            $changed = @($names | Where-Object { !$current.ContainsKey($_) -or !$previous.ContainsKey($_) -or $current[$_] -cne $previous[$_] })
            if ($changed.Count) {
                $safeNames = $changed | ForEach-Object { $_ -replace '[^a-zA-Z0-9_().-]', '?' }
                Write-Host ('CI build environment changed names: ' + ($safeNames -join ', '))
            }
        }
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $path) | Out-Null
        $current | ConvertTo-Json | Set-Content -LiteralPath $path
    } catch { Write-Host 'CI build environment diagnostic unavailable' }
}

function Get-CiContext {
    # Receipts are private to one checkout/job/cache epoch, never uploaded or restored.
    if (!$env:GITHUB_RUN_ID -or !$env:GITHUB_RUN_ATTEMPT -or !$env:GITHUB_JOB) { Write-Host 'CI build receipt disabled: missing job identity'; return }
    foreach ($key in @('ArtifactsPath','BaseOutputPath','OutputPath','Configuration','Wp18CollisionWorkDiagnostic','MSBuildProjectExtensionsPath')) {
        if ([Environment]::GetEnvironmentVariable($key)) { Write-Host ('CI build receipt disabled: custom build environment ' + $key); return }
    }
    $root = & git rev-parse --show-toplevel 2>$null
    if ($LASTEXITCODE -ne 0) { Write-Host 'CI build receipt disabled: Git checkout unavailable'; return }
    $head = & git rev-parse HEAD 2>$null
    if ($LASTEXITCODE -ne 0) { Write-Host 'CI build receipt disabled: source identity unavailable'; return }
    $dirty = @(& git status --porcelain --untracked-files=normal 2>$null)
    if ($LASTEXITCODE -ne 0 -or $dirty.Count) { Write-Host 'CI build receipt disabled: dirty or unreadable checkout'; return }
    $sdk = & $script:DotnetCommand --version
    if ($LASTEXITCODE -ne 0) { Write-Host 'CI build receipt disabled: SDK identity unavailable'; return }
    # Include environment-derived MSBuild properties, without persisting their values.
    # Ignore GitHub step/artifact controls and verified workflow-only orchestration variables.
    # Unknown environment changes remain build inputs and invalidate receipts.
    $stepKeys = @('GITHUB_ENV','GITHUB_OUTPUT','GITHUB_PATH','GITHUB_STATE','GITHUB_STEP_SUMMARY',
        'GITHUB_ACTION','GITHUB_ACTION_REF','GITHUB_ACTION_REPOSITORY','_',
        'GITHUB_ARTIFACTS','GITHUB_ARTIFACTS_LIST',
        'PROJECTS','BATCH_PROOF_OUTCOME','ORBIT_VALIDATED')
    $entries = @(Get-ChildItem Env: | Where-Object Name -NotIn $stepKeys | Sort-Object Name)
    Write-CiEnvironmentChanges $root $entries
    $environment = @($entries | ForEach-Object { "$($_.Name)=$($_.Value)" }) -join "`n"
    $globalJson = Join-Path $root 'global.json'
    $sdkPin = if (Test-Path -LiteralPath $globalJson) { (Get-FileHash -LiteralPath $globalJson).Hash } else { '' }
    $identity = "$root`n$head`n$sdk`n$sdkPin`nRelease`n$environment"
    [pscustomobject]@{ Root = [string]$root; Key = Get-CiHash $identity }
}

function Get-CiOutput([string] $Project, [string] $Root) {
    [xml]$xml = Get-Content -LiteralPath $Project -Raw
    if ($xml.SelectNodes('//TargetFrameworks|//OutputPath|//BaseOutputPath|//ArtifactsPath').Count) { return }
    $name = [IO.Path]::GetFileNameWithoutExtension($Project)
    $assembly = $xml.SelectSingleNode('//AssemblyName')
    $assemblyName = if ($null -ne $assembly) { $assembly.InnerText } else { $name }
    Join-Path $Root "artifacts/bin/$name/release/$assemblyName.dll"
}

function Get-CiReceiptPath($Context, [string] $Project) {
    $base = if ($env:RUNNER_TEMP) { $env:RUNNER_TEMP } else { [IO.Path]::GetTempPath() }
    Join-Path $base ('groundwork-ci-builds/' + (Get-CiHash "$($Context.Key)`n$Project") + '.json')
}

function Test-CiBuilt($Context, [string] $Project) {
    if ($null -eq $Context) { return $false }
    $receipt = Get-CiReceiptPath $Context $Project
    if (!(Test-Path -LiteralPath $receipt)) { Write-Host ('CI build receipt miss (absent): ' + [IO.Path]::GetFileNameWithoutExtension($Project)); return $false }
    try {
        $record = Get-Content -LiteralPath $receipt -Raw | ConvertFrom-Json
        $output = Get-CiOutput $Project $Context.Root
        if (!$output -or !(Test-Path -LiteralPath $output)) { Write-Host ('CI build receipt miss (output missing or unsupported): ' + [IO.Path]::GetFileNameWithoutExtension($Project)); return $false }
        $file = Get-Item -LiteralPath $output
        $matches = $record.Path -ceq $output -and $record.Size -eq $file.Length -and
            $record.WriteTicks -eq $file.LastWriteTimeUtc.Ticks -and $record.Hash -ceq (Get-FileHash -LiteralPath $output).Hash
        if (!$matches) { Write-Host ('CI build receipt miss (output changed): ' + [IO.Path]::GetFileNameWithoutExtension($Project)) }
        return $matches
    } catch { Write-Host ('CI build receipt miss (invalid): ' + [IO.Path]::GetFileNameWithoutExtension($Project)); return $false }
}

function Save-CiBuilt($Context, [string] $Project) {
    if ($null -eq $Context) { return }
    $output = Get-CiOutput $Project $Context.Root
    if (!$output -or !(Test-Path -LiteralPath $output)) { return }
    $receipt = Get-CiReceiptPath $Context $Project
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $receipt) | Out-Null
    $file = Get-Item -LiteralPath $output
    @{ Path = $output; Size = $file.Length; WriteTicks = $file.LastWriteTimeUtc.Ticks; Hash = (Get-FileHash -LiteralPath $output).Hash } |
        ConvertTo-Json | Set-Content -LiteralPath $receipt
}

function Get-CiInvocation([string[]] $Arguments) {
    if ($Arguments.Count -lt 2 -or $Arguments[0] -notin @('test','run','build')) { return }
    $verb = $Arguments[0]; $project = $null; $release = $false
    $forward = [Collections.Generic.List[string]]::new()
    for ($i = 1; $i -lt $Arguments.Count; $i++) {
        $value = $Arguments[$i]
        if ($verb -eq 'run' -and $value -eq '--') {
            for (; $i -lt $Arguments.Count; $i++) { $forward.Add($Arguments[$i]) }
            break
        }
        if ($value -in @('-c','--configuration')) {
            if (++$i -ge $Arguments.Count -or $Arguments[$i] -cne 'Release') { return }
            $release = $true; continue
        }
        if ($value -eq '--project' -and $verb -eq 'run') {
            if (++$i -ge $Arguments.Count -or $project) { return }
            $project = $Arguments[$i]; continue
        }
        if ($value -in @('--no-build','--no-restore','-p:RestoreLockedMode=true')) { continue }
        if ($verb -eq 'test' -and $value -in @('--filter','--logger','--results-directory')) {
            if (++$i -ge $Arguments.Count) { return }
            $forward.Add($value); $forward.Add($Arguments[$i]); continue
        }
        if ($value.StartsWith('-') -or $project -or $verb -eq 'run') { return }
        $project = $value
    }
    if (!$release -or !$project) { return }
    $resolved = Resolve-CiProject $project
    if (!$resolved) { return }
    # Diagnostics/custom global output properties are intentionally outside this helper.
    foreach ($key in @('ArtifactsPath','BaseOutputPath','OutputPath','Configuration','Wp18CollisionWorkDiagnostic','MSBuildProjectExtensionsPath')) {
        if ([Environment]::GetEnvironmentVariable($key)) { return }
    }
    [pscustomobject]@{ Verb = $verb; Project = $resolved; Forward = $forward.ToArray() }
}

function Join-CiArguments([object[]] $Tokens) {
    # PowerShell splits an unquoted function argument -p:Name=value at the colon.
    # Reconstitute native CLI property tokens before parsing or passthrough.
    for ($i = 0; $i -lt $Tokens.Count; $i++) {
        $token = [string]$Tokens[$i]
        if ($token -in @('-p:','/p:','--property:') -and $i + 1 -lt $Tokens.Count) { $token + [string]$Tokens[++$i] } else { $token }
    }
}

function Invoke-CiDotnet {
    # Deliberately no param block: retain normal dotnet CLI argument spelling.
    $original = [string[]]@(Join-CiArguments $args)
    # A bare -- is consumed by PowerShell before a simple function sees $args.
    # Require the quoted native delimiter; never guess where application args begin.
    if ($original.Count -gt 0 -and $original[0] -eq 'run' -and $original -notcontains '--') {
        throw "Invoke-CiDotnet run requires a quoted '--' delimiter before application arguments."
    }
    $call = Get-CiInvocation $original
    if ($null -eq $call) { Invoke-CiNative $original; return }
    $context = Get-CiContext
    if (!(Test-CiBuilt $context $call.Project)) {
        Invoke-CiNative -Arguments @('build', $call.Project, '-c', 'Release', '-p:RestoreLockedMode=true')
        if ($global:LASTEXITCODE -ne 0) { return }
        Save-CiBuilt $context $call.Project
    } else {
        Write-Host ("CI build receipt reused: " + $call.Project)
    }
    if ($call.Verb -eq 'build') { $global:LASTEXITCODE = 0; return }
    $invokeArgs = @($call.Verb)
    if ($call.Verb -eq 'run') { $invokeArgs += '--project' }
    $invokeArgs += @($call.Project, '-c', 'Release', '--no-build', '--no-restore') + $call.Forward
    Invoke-CiNative $invokeArgs
}

function Get-CiShardFilters([string] $Filter, [string[]] $Shards) {
    # Every shard keeps the whole filter. A shard also excludes the names of all earlier shards, and the last one takes
    # everything else. The shards are therefore disjoint and complete by construction, also for tests added later.
    $excluded = [Collections.Generic.List[string]]::new()
    foreach ($shard in $Shards) {
        $names = @($shard -split '\|')
        foreach ($name in $names) { if ($name -cnotmatch '^\w+$') { throw "A shard needs plain test name parts: $shard" } }
        "($Filter)&(" + (($names | ForEach-Object { "FullyQualifiedName~$_" }) -join '|') + ')' + ($excluded -join '')
        foreach ($name in $names) { $excluded.Add("&FullyQualifiedName!~$name") }
    }
    "($Filter)" + ($excluded -join '')
}

function Read-CiShardResults([string] $Path) {
    if (!(Test-Path -LiteralPath $Path -PathType Leaf)) { return }
    [xml]$trx = Get-Content -LiteralPath $Path -Raw
    foreach ($result in $trx.SelectNodes("//*[local-name()='UnitTestResult' and not(ancestor::*[local-name()='InnerResults'])]")) {
        [pscustomobject]@{ Id = $result.GetAttribute('testId'); Name = $result.GetAttribute('testName') }
    }
}

# Usage: Invoke-CiDotnetShards $shards test <project> -c Release --filter '<filter>' <options>
# Runs one filter in parallel processes on this machine. Each entry of $shards is a list of test name parts, 'A|B'.
# Logger file names and results get the number of the shard. Every shard must run tests, and no test may run twice.
function Invoke-CiDotnetShards {
    $shards = @($args[0])
    $arguments = [string[]]@(Join-CiArguments @($args | Select-Object -Skip 1))
    $call = Get-CiInvocation $arguments
    if ($null -eq $call -or $call.Verb -cne 'test') { throw 'Shards support an ordinary Release test command only.' }
    # Processes that run at the same time must not build. A command without --no-build builds or reuses a receipt first.
    if ($arguments -cnotcontains '--no-build') {
        Invoke-CiDotnet build $call.Project -c Release
        if ($global:LASTEXITCODE -ne 0) { return }
    }
    $arguments = @('test', $call.Project, '-c', 'Release', '--no-build', '--no-restore') + $call.Forward
    $at = [Array]::IndexOf($arguments, '--filter')
    if ($at -lt 0 -or $at + 1 -ge $arguments.Count) { throw 'Shards require a filter.' }
    $filters = @(Get-CiShardFilters $arguments[$at + 1] $shards)
    $base = if ($env:RUNNER_TEMP) { $env:RUNNER_TEMP } else { [IO.Path]::GetTempPath() }
    $results = Join-Path $base ('groundwork-ci-shards/' + [guid]::NewGuid().ToString('N'))
    $directoryAt = [Array]::IndexOf($arguments, '--results-directory')
    if ($directoryAt -ge 0) { $results = $arguments[$directoryAt + 1] } else { $arguments += @('--results-directory', $results) }
    $loggerAt = -1
    for ($i = 1; $i -lt $arguments.Count; $i++) {
        if ($arguments[$i - 1] -ceq '--logger' -and $arguments[$i] -clike 'trx;LogFileName=*.trx') { $loggerAt = $i }
    }
    if ($loggerAt -lt 0) { $arguments += @('--logger', 'trx;LogFileName=shard.trx'); $loggerAt = $arguments.Count - 1 }

    $command = (Get-Command $script:DotnetCommand -ErrorAction Stop)
    $children = [Collections.Generic.List[object]]::new()
    $failed = 0
    $seen = @{}
    try {
        for ($i = 0; $i -lt $filters.Count; $i++) {
            $start = [Diagnostics.ProcessStartInfo]::new()
            $start.WorkingDirectory = (Get-Location -PSProvider FileSystem).ProviderPath
            $start.UseShellExecute = $false
            $start.RedirectStandardOutput = $true
            $start.RedirectStandardError = $true
            if ($command.CommandType -eq 'ExternalScript') {
                $start.FileName = (Get-Process -Id $PID).Path
                foreach ($argument in @('-NoProfile', '-File', $command.Source)) { $start.ArgumentList.Add($argument) }
            } else { $start.FileName = $command.Source }
            $native = @($arguments)
            $native[$at + 1] = $filters[$i]
            $native[$loggerAt] = $native[$loggerAt] -creplace '\.trx$', "-$($i + 1).trx"
            foreach ($argument in $native) { $start.ArgumentList.Add($argument) }
            $trx = Join-Path $results ($native[$loggerAt] -creplace '^trx;LogFileName=', '')
            if (Test-Path -LiteralPath $trx) { throw "Fresh shard results required: $trx" }
            $process = [Diagnostics.Process]::Start($start)
            $children.Add([pscustomobject]@{ Number = $i + 1; Process = $process; Trx = $trx; Clock = [Diagnostics.Stopwatch]::StartNew()
                Out = $process.StandardOutput.ReadToEndAsync(); Error = $process.StandardError.ReadToEndAsync() })
        }
        $waiting = [Collections.Generic.List[object]]::new($children)
        while ($waiting.Count) {
            $done = @($waiting | Where-Object { $_.Process.HasExited })
            if (!$done.Count) { Start-Sleep -Milliseconds 100; continue }
            foreach ($child in $done) {
                [void]$waiting.Remove($child)
                $child.Process.WaitForExit()
                Write-Host $child.Out.GetAwaiter().GetResult()
                Write-Host $child.Error.GetAwaiter().GetResult()
                $code = $child.Process.ExitCode
                $tests = @(Read-CiShardResults $child.Trx)
                Write-Host ("CI shard $($child.Number)/$($filters.Count): exit $code, $($tests.Count) results, " +
                    "$([int]$child.Clock.Elapsed.TotalSeconds) s; $($filters[$child.Number - 1])")
                if ($code -ne 0 -and $failed -eq 0) { $failed = $code }
                if (!$tests.Count) { Write-Host "CI shard $($child.Number) ran no test."; if ($failed -eq 0) { $failed = 1 } }
                foreach ($test in $tests) {
                    $key = "$($test.Id) $($test.Name)"
                    if ($seen.ContainsKey($key) -and $seen[$key] -ne $child.Number) {
                        Write-Host "CI shards ran a test twice: $($test.Name)"
                        if ($failed -eq 0) { $failed = 1 }
                    }
                    $seen[$key] = $child.Number
                }
            }
        }
        Write-Host "CI shards: $($seen.Count) results in $($filters.Count) processes"
    } finally {
        foreach ($child in $children) {
            if (!$child.Process.HasExited) { $child.Process.Kill($true) }
            $child.Process.Dispose()
        }
    }
    $global:LASTEXITCODE = $failed
}

function Invoke-CiBuildProjects {
    param([Parameter(Mandatory)][string[]] $Projects)
    $resolved = @($Projects | ForEach-Object {
        $project = Resolve-CiProject $_
        if (!$project) { throw "Not one project: $_" }
        $project
    } | Sort-Object -Unique)
    if (!$resolved.Count) { $global:LASTEXITCODE = 0; return }
    $context = Get-CiContext
    $pending = @($resolved | Where-Object { !(Test-CiBuilt $context $_) })
    if (!$pending.Count) { $global:LASTEXITCODE = 0; return }
    $base = if ($env:RUNNER_TEMP) { $env:RUNNER_TEMP } else { [IO.Path]::GetTempPath() }
    $solution = Join-Path $base ('groundwork-ci-' + [guid]::NewGuid().ToString('N') + '.slnx')
    try {
        $entries = $pending | ForEach-Object { '  <Project Path="' + [Security.SecurityElement]::Escape($_) + '" />' }
        @('<Solution>') + $entries + '</Solution>' | Set-Content -LiteralPath $solution
        # A generated solution builds project references outside it in their default (Debug) configuration;
        # keep every transitive reference in Release so later --no-build tests and benchmarks run optimized code.
        Invoke-CiNative -Arguments @('build', $solution, '-c', 'Release', '-p:RestoreLockedMode=true', '-p:ShouldUnsetParentConfigurationAndPlatform=false')
        if ($global:LASTEXITCODE -ne 0) { return }
        foreach ($project in $pending) { Save-CiBuilt $context $project }
    } finally { Remove-Item -LiteralPath $solution -ErrorAction SilentlyContinue }
}

Export-ModuleMember -Function Invoke-CiDotnet, Invoke-CiDotnetShards, Invoke-CiBuildProjects
