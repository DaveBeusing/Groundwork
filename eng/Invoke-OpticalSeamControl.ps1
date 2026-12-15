# CI-only mixed-shader correctness control, never a package or WYU source overlay.
# Remove with optical-seam-control.yml before merging PR363.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('baseline','candidate')][string]$Arm,
    [Parameter(Mandatory)][string]$SubjectRoot,
    [Parameter(Mandatory)][string]$EvidenceRoot
)
function Get-OpticalControlProvenance {
    param([Parameter(Mandatory)][string]$ShaderDirectory, [Parameter(Mandatory)][string]$SourcePath)
    $manifestPath = Join-Path $ShaderDirectory 'shader-provenance.json'
    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    if ($manifest.packageId -cne 'Microsoft.Direct3D.DXC' -or
        $manifest.packageVersion -cne '1.9.2609.5' -or
        $manifest.packageSha256 -cne '73CFA082245918C2CC1EC6740250EB7377E83A757B3B3A3E16E0D71535BFBFC3') {
        throw 'Unexpected verified shader-build toolchain package.'
    }
    if ([string]::IsNullOrWhiteSpace($manifest.compilerIdentity)) { throw 'Compiler identity missing.' }
    foreach ($tool in @('dxc.exe','dxcompiler.dll','dxil.dll','dxv.exe')) {
        $entry = @($manifest.toolHashes | Where-Object { $_.file -ceq $tool })
        if ($entry.Count -ne 1 -or $entry[0].sha256 -cnotmatch '^[0-9A-F]{64}$') { throw "Invalid tool identity: $tool" }
    }
    $sourceHash = (Get-FileHash -LiteralPath $SourcePath -Algorithm SHA256).Hash
    $optical = @($manifest.shaders | Where-Object { $_.source -ceq 'Optical.hlsl' })
    if ($optical.Count -ne 3) { throw 'Expected three compiled optical peers.' }
    foreach ($name in @('Optical.ps.dxil','VolumeOptical.ps.dxil','VolumeCloudOptical.ps.dxil')) {
        $entry = @($optical | Where-Object { $_.output -ceq $name })
        if ($entry.Count -ne 1 -or $entry[0].sourceSha256 -cne $sourceHash -or
            $entry[0].sha256 -cnotmatch '^[0-9A-F]{64}$' -or
            (Get-FileHash -LiteralPath (Join-Path $ShaderDirectory $name) -Algorithm SHA256).Hash -cne $entry[0].sha256) {
            throw "Compiled optical/source identity mismatch: $name"
        }
    }
    [pscustomobject]@{ manifestSha256=(Get-FileHash -LiteralPath $manifestPath -Algorithm SHA256).Hash;
        packageId=$manifest.packageId; packageVersion=$manifest.packageVersion; packageSha256=$manifest.packageSha256;
        compilerIdentity=$manifest.compilerIdentity; toolHashes=$manifest.toolHashes; compiledOpticalShaders=$optical }
}

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$baseline = 'a8cc46f5bddee3cddbc5f357b11bcdd4ee8f7d91'
$candidate = '07c6ebb170de13d019530259a7003fa7f243afff'
$shader = 'src/Groundwork.Rendering.D3D12/Shaders/Optical.hlsl'
$fixture = 'tests/Groundwork.Rendering.D3D12.Tests/PropPrecisePositionNativeTests.cs'
$project = 'tests/Groundwork.Rendering.D3D12.Tests/Groundwork.Rendering.D3D12.Tests.csproj'
$names = @('WarpPrecisePropPositionOrdinaryRealRadiusPreservesLegacyPixels',
    'WarpPrecisePropPositionMaterialRealRadiusPreservesLegacyPixels',
    'WarpPrecisePropPositionBoundsMaterialPreservesLegacyPixels')
$filter = ($names | ForEach-Object { "FullyQualifiedName=Groundwork.Rendering.D3D12.Tests.PresentationSmokeTests.$_" }) -join '|'
New-Item -ItemType Directory -Path $EvidenceRoot -Force | Out-Null
$receipt = [ordered]@{ arm=$Arm; candidate=$candidate; baseline=$baseline; qualification=$false; success=$false }
Push-Location -LiteralPath $SubjectRoot
try {
    $head = (git rev-parse HEAD).Trim()
    if ($LASTEXITCODE -ne 0 -or $head -cne $candidate) { throw 'Unexpected subject commit.' }
    $productDelta = @(git diff --name-only $baseline $candidate -- src)
    if ($LASTEXITCODE -ne 0 -or $productDelta.Count -ne 1 -or $productDelta[0] -cne $shader) { throw 'Control requires identical product source except Optical.hlsl.' }
    $fixtureDelta = @(git diff --name-only $baseline $candidate -- $fixture 'tests/Groundwork.Rendering.D3D12.Tests/VolumeAuroraNativeTests.cs')
    if ($LASTEXITCODE -ne 0 -or $fixtureDelta.Count -ne 0) { throw 'Native fixture changed between controls.' }
    $shaderSource = if ($Arm -eq 'baseline') { $baseline } else { $candidate }
    # The second arm deliberately shares the checkout and host. Restore explicitly
    # for BOTH arms, never assuming that checkout contents remain at HEAD.
    git restore --source=$shaderSource --worktree -- $shader
    if ($LASTEXITCODE -ne 0) { throw 'Cannot restore pinned arm shader.' }
    $expectedBlob = (git rev-parse "${shaderSource}:$shader").Trim()
    $actualBlob = (git hash-object --path=$shader $shader).Trim()
    if ($LASTEXITCODE -ne 0 -or $actualBlob -cne $expectedBlob) { throw 'Shader blob binding failed.' }
    $receipt.shaderSource = $shaderSource
    $receipt.shaderBlob = $actualBlob
    $receipt.shaderDiskSha256 = (Get-FileHash -LiteralPath $shader -Algorithm SHA256).Hash
    $receipt.fixtureSha256 = (Get-FileHash -LiteralPath $fixture -Algorithm SHA256).Hash
    $receipt.harnessSha256 = (Get-FileHash -LiteralPath $PSCommandPath -Algorithm SHA256).Hash
    $receipt.runnerImage = $env:ImageVersion
    $receipt.hostIdentity = $env:COMPUTERNAME
    $receipt.osDescription = [Runtime.InteropServices.RuntimeInformation]::OSDescription
    $receipt.osVersion = [Environment]::OSVersion.VersionString
    $receipt.job = $env:GITHUB_JOB
    $receipt.runnerArchitecture = $env:RUNNER_ARCH
    dotnet --info | Out-File (Join-Path $EvidenceRoot 'dotnet-info.txt')
    dotnet build $project -c Release -t:Rebuild -p:RestoreLockedMode=true *> (Join-Path $EvidenceRoot 'build.log')
    if ($LASTEXITCODE -ne 0) { throw 'Control build failed; see retained build.log.' }
    $artifacts = Join-Path $SubjectRoot 'artifacts'
    $receipt.binaries = @(Get-ChildItem (Join-Path $artifacts 'bin') -Filter '*.dll' -Recurse -File |
        Where-Object { $_.Name -in @('Groundwork.Rendering.D3D12.dll','Groundwork.Rendering.D3D12.Tests.dll') } |
        ForEach-Object { @{ path=$_.FullName; sha256=(Get-FileHash -LiteralPath $_.FullName).Hash } })
    $primaryEngine = Join-Path $artifacts 'bin/Groundwork.Rendering.D3D12/release/Groundwork.Rendering.D3D12.dll'
    $testEngine = Join-Path $artifacts 'bin/Groundwork.Rendering.D3D12.Tests/release/Groundwork.Rendering.D3D12.dll'
    $primaryHash = (Get-FileHash -LiteralPath $primaryEngine -Algorithm SHA256).Hash
    $testHash = (Get-FileHash -LiteralPath $testEngine -Algorithm SHA256).Hash
    if ($primaryHash -cne $testHash) { throw 'Actual test-output engine differs from the primary engine build.' }
    $receipt.testOutputEngine = @{ primary=$primaryEngine; testOutput=$testEngine; sha256=$testHash }
    $runtimeConfig = Join-Path $artifacts 'bin/Groundwork.Rendering.D3D12.Tests/release/Groundwork.Rendering.D3D12.Tests.runtimeconfig.json'
    Copy-Item -LiteralPath $runtimeConfig -Destination (Join-Path $EvidenceRoot 'test.runtimeconfig.json')
    $receipt.testRuntimeConfigSha256 = (Get-FileHash -LiteralPath $runtimeConfig -Algorithm SHA256).Hash
    $shaderDirectory = Join-Path $artifacts 'obj/Groundwork.Rendering.D3D12/release/shaders'
    $receipt.shaderProvenance = Get-OpticalControlProvenance -ShaderDirectory $shaderDirectory -SourcePath $shader
    Copy-Item -LiteralPath (Join-Path $shaderDirectory 'shader-provenance.json') -Destination (Join-Path $EvidenceRoot 'shader-provenance.json')
    dotnet test $project -c Release --no-build --no-restore --filter $filter --blame-hang --blame-hang-timeout 90s --blame-hang-dump-type none --logger 'trx;LogFileName=control.trx' --logger 'console;verbosity=detailed' --results-directory $EvidenceRoot *> (Join-Path $EvidenceRoot 'test.log')
    $receipt.testExitCode = $LASTEXITCODE
    [xml]$trx = Get-Content (Join-Path $EvidenceRoot 'control.trx') -Raw
    $results = @($trx.TestRun.Results.UnitTestResult)
    $receipt.results = @($results | ForEach-Object { @{name=$_.testName; outcome=$_.outcome} })
    if ($results.Count -ne 3) { throw 'Expected exactly three test results.' }
    foreach ($name in $names) {
        $match = @($results | Where-Object { $_.testName -ceq $name })
        if ($match.Count -ne 1 -or $match[0].outcome -cne 'Passed') { throw "Required control did not pass: $name" }
    }
    if ($receipt.testExitCode -ne 0) { throw 'Test process failed.' }
    $receipt.success = $true
}
finally {
    $testLog = Join-Path $EvidenceRoot 'test.log'
    if (Test-Path -LiteralPath $testLog) {
        $receipt.adapterEvidence = @(Select-String -LiteralPath $testLog -Pattern 'DXGI adapter' | Select-Object -First 16 -ExpandProperty Line)
    }
    $receipt | ConvertTo-Json -Depth 8 | Set-Content (Join-Path $EvidenceRoot 'identity-and-result.json')
    Pop-Location
}
