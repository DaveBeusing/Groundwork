# Fake backend only: no SDK build, native GPU work, benchmark or network.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$module = Import-Module (Join-Path $PSScriptRoot '../scripts/CiBuild.psm1') -Force -PassThru
function Assert-Ci([bool]$Condition, [string]$Message) { if (!$Condition) { throw $Message } }
$fixture = Join-Path ([IO.Path]::GetTempPath()) ('groundwork-ci-test-' + [guid]::NewGuid().ToString('N'))
$keys = @('CI_FAKE_SHARD','RUNNER_TEMP','NUGET_PACKAGES','GITHUB_RUN_ID','GITHUB_RUN_ATTEMPT','GITHUB_JOB','CI_FAKE_ROOT','CI_FAKE_FAIL_BUILD','CI_FAKE_FAIL_TEST','Wp18CollisionWorkDiagnostic','PROJECTS','BATCH_PROOF_OUTCOME','ORBIT_VALIDATED','GITHUB_ARTIFACTS','GITHUB_ARTIFACTS_LIST','CI_UNKNOWN_BUILD_INPUT')
$old = @{}; foreach ($key in $keys) { $old[$key] = [Environment]::GetEnvironmentVariable($key) }
New-Item -ItemType Directory -Path $fixture | Out-Null
try {
    $env:RUNNER_TEMP = Join-Path $fixture 'temp'; $env:CI_FAKE_ROOT=$fixture
    New-Item -ItemType Directory -Path $env:RUNNER_TEMP | Out-Null
    $env:NUGET_PACKAGES=Join-Path $fixture 'cache-a'; $env:GITHUB_RUN_ID='test-run'; $env:GITHUB_RUN_ATTEMPT='1'; $env:GITHUB_JOB='windows'
    $env:CI_FAKE_FAIL_BUILD=$null; $env:CI_FAKE_FAIL_TEST=$null; $env:Wp18CollisionWorkDiagnostic=$null
    $fake = Join-Path $fixture 'fake-dotnet.ps1'
    $fakeBody = {
        if ($args[0] -eq '--version') { '10.0.fake'; $global:LASTEXITCODE=0; return }
        ConvertTo-Json -Compress -InputObject ([string[]]$args) | Add-Content (Join-Path $env:CI_FAKE_ROOT 'calls.jsonl')
        if ($args[0] -eq 'build') {
            if ($env:CI_FAKE_FAIL_BUILD) { $global:LASTEXITCODE=7; return }
            $projects = if ([IO.Path]::GetExtension($args[1]) -eq '.slnx') { ([xml](Get-Content $args[1] -Raw)).Solution.Project.Path } else { @($args[1]) }
            foreach ($project in $projects) {
                $name=[IO.Path]::GetFileNameWithoutExtension($project)
                $output=Join-Path $env:CI_FAKE_ROOT "artifacts/bin/$name/release/$name.dll"
                New-Item -ItemType Directory -Force (Split-Path -Parent $output) | Out-Null
                [IO.File]::WriteAllText($output,[guid]::NewGuid().ToString('N'))
            }
        }
        $global:LASTEXITCODE=if ($args[0] -eq 'test' -and $env:CI_FAKE_FAIL_TEST) { 9 } else { 0 }
    }
    $shardFake = Join-Path $fixture 'fake-shard-dotnet.ps1'
    {
        # Writes results for its shard. CI_FAKE_SHARD holds a fault: 'fail', 'empty' or 'twice'.
        if ($args[0] -eq '--version') { '10.0.fake'; exit 0 }
        $value = @{}
        for ($i = 0; $i -lt $args.Count - 1; $i++) { if ($args[$i].StartsWith('--')) { $value[$args[$i]] = $args[$i + 1] } }
        $name = $value['--logger'] -replace '^trx;LogFileName=', ''
        New-Item -ItemType Directory -Force $value['--results-directory'] | Out-Null
        ConvertTo-Json -Compress -InputObject ([string[]]$args) | Set-Content (Join-Path $env:CI_FAKE_ROOT "temp/$name.json")
        $second = $name.EndsWith('-2.trx')
        $id = if ($env:CI_FAKE_SHARD -eq 'twice') { 'same' } else { $name }
        $test = if ($second -and $env:CI_FAKE_SHARD -eq 'empty') { '' } else { "<UnitTestResult testId='$id' testName='T' />" }
        "<TestRun xmlns='http://microsoft.com/schemas/VisualStudio/TeamTest/2010'><Results>$test</Results></TestRun>" |
            Set-Content (Join-Path $value['--results-directory'] $name)
        "output of $name"
        if ($second -and $env:CI_FAKE_SHARD -eq 'fail') { exit 9 }
        exit 0
    }.ToString() | Set-Content -LiteralPath $shardFake
    $fakeBody.ToString() | Set-Content -LiteralPath $fake
    & $module { param($Path) $script:DotnetCommand=$Path } $fake
    Push-Location $fixture
    try {
        '<Project />' | Set-Content A.csproj; '<Project />' | Set-Content B.csproj; '<Project />' | Set-Content C.csproj
        '{"sdk":{"version":"10.0.fake"}}' | Set-Content global.json
        "artifacts/`ntemp/`ncalls.jsonl`n" | Set-Content .gitignore
        & git init -q; if ($LASTEXITCODE) { throw 'Fixture git init failed' }
        & git add A.csproj B.csproj C.csproj global.json .gitignore fake-dotnet.ps1 fake-shard-dotnet.ps1
        & git -c user.name=CiTest -c user.email=ci-test@example.invalid commit -qm fixture
        if ($LASTEXITCODE) { throw 'Fixture commit failed' }
        function Calls { @(Get-Content calls.jsonl | ForEach-Object { ,(ConvertFrom-Json $_ -NoEnumerate) }) }
        function Builds { @((Calls) | Where-Object { $_[0] -eq 'build' }).Count }
        Invoke-CiDotnet test A.csproj -c Release -p:RestoreLockedMode=true --filter 'Name~A|Name~B' --logger 'trx;LogFileName=a.trx'
        Assert-Ci ($LASTEXITCODE -eq 0 -and (Builds) -eq 1) 'First call must build'
        Invoke-CiDotnet test A.csproj -c Release --no-build --no-restore --filter Name~Second
        Assert-Ci ((Builds) -eq 1) 'Successful receipt must reuse build'
        $last=(Calls)[-1]; Assert-Ci ($last -contains '--no-build' -and $last -contains '--no-restore' -and $last -contains 'Name~Second') 'Preserve test args'
        $output=Join-Path $fixture 'artifacts/bin/A/release/A.dll'
        Add-Content $output 'changed'
        Invoke-CiDotnet build A.csproj -c Release
        Assert-Ci ((Builds) -eq 2) 'Changed output must invalidate receipt'
        Remove-Item $output
        Invoke-CiDotnet build A.csproj -c Release
        Assert-Ci ((Builds) -eq 3) 'Missing output must invalidate receipt'
        $env:NUGET_PACKAGES=Join-Path $fixture 'cache-b'
        Invoke-CiDotnet build A.csproj -c Release
        Assert-Ci ((Builds) -eq 4) 'Fresh package cache must invalidate receipts'
        $env:CI_FAKE_FAIL_TEST='1'
        Invoke-CiDotnet test A.csproj -c Release
        Assert-Ci ($LASTEXITCODE -eq 9) 'Test failure must be returned without retry'
        $env:CI_FAKE_FAIL_TEST=$null
        $env:CI_FAKE_FAIL_BUILD='1'; $prior=(Calls).Count
        Invoke-CiDotnet test B.csproj -c Release
        Assert-Ci ($LASTEXITCODE -eq 7 -and (Calls).Count -eq $prior+1) 'Failed build must not launch test'
        $env:CI_FAKE_FAIL_BUILD=$null
        Invoke-CiDotnet test B.csproj -c Release
        Assert-Ci ($LASTEXITCODE -eq 0 -and (Calls)[-2][0] -eq 'build') 'Failed build must not publish receipt'
        $prior=(Calls).Count
        Invoke-CiDotnet test A.csproj -c Release -p:Wp18CollisionWorkDiagnostic=true -p:ArtifactsPath=diagnostics --filter Name~Diagnostic
        $last=(Calls)[-1]
        Assert-Ci ((Calls).Count -eq $prior+1 -and $last -contains '-p:ArtifactsPath=diagnostics' -and $last -notcontains '--no-build') 'Diagnostic property must passthrough'
        Invoke-CiDotnet test A.csproj -c Debug --filter Name~Debug
        Assert-Ci ((Calls)[-1] -contains 'Debug') 'Unsupported configuration must passthrough'
        $a=Get-Content A.csproj -Raw; Add-Content A.csproj '<!-- dirty -->'
        $prior=Builds
        Invoke-CiDotnet build A.csproj -c Release; Invoke-CiDotnet build A.csproj -c Release
        Assert-Ci ((Builds) -eq $prior+2) 'Dirty tracked source must not reuse receipts'
        [IO.File]::WriteAllText((Join-Path $fixture 'A.csproj'),$a)
        $env:GITHUB_RUN_ID='graph-run'; $prior=Builds
        Invoke-CiBuildProjects -Projects @('A.csproj','B.csproj')
        Assert-Ci ($LASTEXITCODE -eq 0 -and (Builds) -eq $prior+1 -and (Calls)[-1][1].EndsWith('.slnx')) 'Batch must build one solution graph'
        Assert-Ci ((Calls)[-1] -contains '-p:ShouldUnsetParentConfigurationAndPlatform=false') 'Batch references must stay in the requested configuration'
        Invoke-CiDotnet build A.csproj -c Release; Invoke-CiDotnet build B.csproj -c Release
        Assert-Ci ((Builds) -eq $prior+1) 'Graph must record selected direct projects'
        $transitive=Join-Path $fixture 'artifacts/bin/C/release/C.dll'
        New-Item -ItemType Directory -Force (Split-Path -Parent $transitive) | Out-Null
        Set-Content $transitive 'transitive-build-output'
        Invoke-CiDotnet build C.csproj -c Release
        Assert-Ci ((Builds) -eq $prior+2) 'Unregistered transitive output must not count as a direct receipt'
        Invoke-CiDotnet run --project C.csproj -c Release '--' --verify-only --case 'one two'
        $last=(Calls)[-1]
        Assert-Ci ($last[0] -eq 'run' -and $last -contains '--' -and $last -contains '--no-build' -and $last -contains '--no-restore' -and $last -contains '--verify-only' -and $last -contains 'one two') 'Run application args must survive unchanged'
        Invoke-CiDotnet run --project C.csproj -c Release -p:RestoreLockedMode=true '--' --hierarchy-verify --watchdog true --seconds 30
        $last=(Calls)[-1]
        Assert-Ci ($last -contains '--' -and $last -contains '--no-build' -and $last -contains '--no-restore' -and $last -contains '--hierarchy-verify' -and $last -contains '--watchdog' -and $last -contains 'true' -and $last -contains '30') 'Run separator, property and boolean/watchdog arguments must survive'
        $filter='(FullyQualifiedName~A|FullyQualifiedName~B)&FullyQualifiedName!~Hardware'
        Invoke-CiDotnet test C.csproj -c Release -p:RestoreLockedMode=true --filter $filter --results-directory 'result path/with spaces'
        $last=(Calls)[-1]
        Assert-Ci ($last -contains $filter -and $last -contains 'result path/with spaces') 'Quoted filter and result path must remain single arguments'
        Invoke-CiDotnet test C.csproj -c Release --blame-hang --blame-hang-timeout 2m --filter $filter
        $last=(Calls)[-1]
        Assert-Ci ($last -contains '--blame-hang' -and $last -contains '2m' -and $last -contains $filter -and $last -notcontains '--no-build') 'Unsupported watchdog flags must passthrough unchanged'
        Invoke-CiDotnet build C.csproj -c Release
        $prior=Builds
        $env:PROJECTS='workflow-selection-only'; $env:BATCH_PROOF_OUTCOME='success'; $env:ORBIT_VALIDATED='true'
        Invoke-CiDotnet build C.csproj -c Release
        Assert-Ci ((Builds) -eq $prior) 'Workflow-only orchestration changes must reuse receipts'
        $env:GITHUB_ARTIFACTS='runner-step-one'; $env:GITHUB_ARTIFACTS_LIST='runner-list-one'
        Invoke-CiDotnet build C.csproj -c Release
        $env:GITHUB_ARTIFACTS='runner-step-two'; $env:GITHUB_ARTIFACTS_LIST='runner-list-two'
        Invoke-CiDotnet build C.csproj -c Release
        Assert-Ci ((Builds) -eq $prior) 'Observed per-step artifact controls must not invalidate builds'
        $privateValue='private-environment-value-for-ci-test'
        $env:CI_UNKNOWN_BUILD_INPUT=$privateValue
        $diagnosticOutput=@(& { Invoke-CiDotnet build C.csproj -c Release } 6>&1) -join "`n"
        Assert-Ci ((Builds) -eq $prior+1) 'Unknown environment changes must invalidate receipts'
        Assert-Ci ($diagnosticOutput.Contains('CI_UNKNOWN_BUILD_INPUT') -and $diagnosticOutput.Contains('receipt miss')) 'Miss diagnostics must name the changed variable and miss reason'
        $privateHash=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($privateValue)))
        Assert-Ci (!$diagnosticOutput.Contains($privateValue) -and !$diagnosticOutput.Contains($privateHash)) 'Diagnostics must disclose neither values nor per-variable fingerprints'
        New-Item -ItemType Directory 'project path' | Out-Null
        '<Project />' | Set-Content 'project path/D.csproj'
        Invoke-CiDotnet run --project 'project path/D.csproj' -c Release '--' --verify-only
        $last=(Calls)[-1]
        Assert-Ci ($last -contains (Resolve-Path -LiteralPath 'project path/D.csproj').Path -and $last -contains '--verify-only') 'Project path with spaces must remain one argument'
        $rejected=$false
        try { Invoke-CiDotnet run --project C.csproj -c Release -- --verify-only } catch { $rejected=$_.Exception.Message.Contains("quoted '--'") }
        Assert-Ci $rejected 'Bare PowerShell separator must fail clearly rather than drop native args'
        Invoke-CiDotnet build A.csproj -c Release
        $prior=Builds
        $source='Name~X|Name~Y'
        $filters=@(& $module { param($Filter) Get-CiShardFilters $Filter @('A|B','C') } $source)
        Assert-Ci ($filters.Count -eq 3 -and $filters[0] -ceq "($source)&(FullyQualifiedName~A|FullyQualifiedName~B)" -and
            $filters[1] -ceq "($source)&(FullyQualifiedName~C)&FullyQualifiedName!~A&FullyQualifiedName!~B" -and
            $filters[2] -ceq "($source)&FullyQualifiedName!~A&FullyQualifiedName!~B&FullyQualifiedName!~C") 'Shards must be disjoint and the last one must take the rest'
        function Shards([string] $Fault) {
            $env:CI_FAKE_SHARD=$Fault
            Remove-Item 'temp/shards' -Recurse -Force -ErrorAction SilentlyContinue
            & $module { param($Path) $script:DotnetCommand=$Path } $shardFake
            try {
                @(& { Invoke-CiDotnetShards @('A|B','C') test A.csproj -c Release --no-build --no-restore --filter $source --results-directory (Join-Path $fixture 'temp/shards') --logger 'trx;LogFileName=s.trx' } 6>&1) -join "`n"
            } finally { & $module { param($Path) $script:DotnetCommand=$Path } $fake; $env:CI_FAKE_SHARD=$null }
        }
        $text=Shards ''
        Assert-Ci ($LASTEXITCODE -eq 0 -and $text.Contains('CI shards: 3 results in 3 processes')) 'Every shard must run and report'
        for ($i=1; $i -le 3; $i++) {
            $call=Get-Content "temp/s-$i.trx.json" -Raw | ConvertFrom-Json
            Assert-Ci ($call[0] -ceq 'test' -and $call -ccontains '--no-build' -and $call -ccontains '--no-restore' -and $call -ccontains $filters[$i-1] -and
                $text.Contains("output of s-$i.trx")) 'Shards must keep the command and print their output'
        }
        [void](Shards 'fail'); Assert-Ci ($LASTEXITCODE -eq 9) 'A failed shard must fail the command'
        [void](Shards 'empty'); Assert-Ci ($LASTEXITCODE -ne 0) 'A shard without tests must fail'
        [void](Shards 'twice'); Assert-Ci ($LASTEXITCODE -ne 0) 'A test in two shards must fail'
        Assert-Ci ((Builds) -eq $prior) 'Shards must not build with --no-build'
        $env:CI_FAKE_FAIL_BUILD='1'; Add-Content (Join-Path $fixture 'artifacts/bin/A/release/A.dll') 'changed'
        Invoke-CiDotnetShards @('A') test A.csproj -c Release -p:RestoreLockedMode=true --filter $source
        Assert-Ci ($LASTEXITCODE -eq 7 -and (Calls)[-1][0] -eq 'build') 'A failed build must not start shards'
        $env:CI_FAKE_FAIL_BUILD=$null
        foreach ($wrong in @({ Invoke-CiDotnetShards @('A') run --project A.csproj -c Release '--' x }, { Invoke-CiDotnetShards @('A') test A.csproj -c Release },
            { Invoke-CiDotnetShards @('A&B') test A.csproj -c Release --no-build --no-restore --filter $source })) {
            $rejected=$false
            try { & $wrong } catch { $rejected=$true }
            Assert-Ci $rejected 'Unsupported shard calls must be refused'
        }
        # Shader receipts reuse only exact inputs and untouched outputs.
        . (Join-Path $PSScriptRoot '../../eng/D3D12ShaderReceipt.ps1')
        $shaders = Join-Path $fixture 'shaders'; New-Item -ItemType Directory -Path $shaders | Out-Null
        $in = Join-Path $fixture 'a.hlsl'; $a = Join-Path $shaders 'a.dxil'; $b = Join-Path $shaders 'b.dxil'
        'source' | Set-Content $in; 'one' | Set-Content $a; 'two' | Set-Content $b
        $key = Get-ShaderInputKey @($in) @('determinism True')
        Assert-Ci (!(Test-ShaderReceipt $shaders $key)) 'Output without a receipt must not be reused'
        Write-ShaderReceipt $shaders $key @('a.dxil', 'b.dxil')
        Assert-Ci ((Test-ShaderReceipt $shaders $key) -and $key -ceq (Get-ShaderInputKey @($in) @('determinism True'))) 'Unchanged shaders must be reused'
        Assert-Ci (!(Test-ShaderReceipt $shaders (Get-ShaderInputKey @($in) @('determinism False')))) 'Another determinism request must rebuild'
        'changed' | Set-Content $in
        Assert-Ci (!(Test-ShaderReceipt $shaders (Get-ShaderInputKey @($in) @('determinism True')))) 'A changed source must rebuild'
        'changed' | Set-Content $b; Assert-Ci (!(Test-ShaderReceipt $shaders $key)) 'A changed output must rebuild'
        Remove-Item $b; Assert-Ci (!(Test-ShaderReceipt $shaders $key)) 'A missing output must rebuild'
        'two' | Set-Content $b; Assert-Ci (Test-ShaderReceipt $shaders $key) 'The receipt must follow the content'
        $receipt = Join-Path $shaders 'shaders.receipt'; Set-Content $receipt $key
        Assert-Ci (!(Test-ShaderReceipt $shaders $key)) 'A receipt without files must rebuild'
        Write-ShaderReceipt $shaders $key @('a.dxil', 'b.dxil'); Remove-ShaderReceipt $shaders
        Assert-Ci (!(Test-ShaderReceipt $shaders $key)) 'A removed receipt must rebuild'
        'PASSED: build receipts, shader receipts, failures, cache/output/source invalidation, CLI passthrough and direct-project graph'
    } finally { Pop-Location }
} finally {
    foreach ($key in $keys) { [Environment]::SetEnvironmentVariable($key,$old[$key]) }
    Remove-Module $module.Name -ErrorAction SilentlyContinue
    $tempRoot=[IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd([IO.Path]::DirectorySeparatorChar)+[IO.Path]::DirectorySeparatorChar
    if (![IO.Path]::GetFullPath($fixture).StartsWith($tempRoot,[StringComparison]::OrdinalIgnoreCase)) { throw 'Unsafe fixture cleanup path' }
    Remove-Item -LiteralPath $fixture -Recurse -Force
}
