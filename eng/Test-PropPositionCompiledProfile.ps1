# Consumed only by Build-D3D12Shaders.ps1 using the verified DXC's own disassembly.
# Exact reviewed DXIL+dumps anchor graph topology; backward slicing independently
# rejects weakening flags anywhere contributing to SV_Position, including qnorm.
function Test-PropPositionCompiledProfile([string]$DumpPath, [string]$DxilPath, [string]$OutputName) {
    $text = [IO.File]::ReadAllText($DumpPath)
    $definitions = @{}
    foreach ($line in ($text -split "`n")) {
        if ($line -match '^\s*(%[\w.]+)\s*=\s*(.*)$') { $definitions[$Matches[1]] = $Matches[2] }
    }
    $pending = [Collections.Generic.Stack[string]]::new()
    $visited = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $stores = 0
    foreach ($line in ($text -split "`n")) {
        if ($line -match '@dx\.op\.storeOutput\.f32\(i32 5, i32 0, i32 0, i8 [0-3], float (%[\w.]+)\)') {
            $pending.Push($Matches[1]); $stores++
        }
    }
    $valid = $stores -eq 4
    $rsqrt = 0; $casts = 0; $products = 0; $adds = 0; $subtractions = 0
    while ($pending.Count -ne 0) {
        $name = $pending.Pop()
        if (!$visited.Add($name)) { continue }
        if (!$definitions.ContainsKey($name)) { $valid = $false; continue }
        $rhs = $definitions[$name]
        if ($rhs -match '\b(fast|reassoc|contract|afn|arcp|nnan|ninf|nsz)\b') { $valid = $false }
        if ($rhs -match '\b(fdiv|frem)\b|@dx\.op\.(dot|tertiary)') { $valid = $false }
        if ($rhs -match '\b(fadd|fmul|fsub)\b') {
            switch ($Matches[1]) { fadd {$adds++} fmul {$products++} fsub {$subtractions++} }
        }
        if ($rhs -match 'sitofp i32 .* to float') { $casts++ }
        if ($rhs -match '@dx\.op\.unary\.f32\(i32 25,') { $rsqrt++ }
        # Every SSA predecessor, including conversions and all qnorm operands,
        # is visited; type names are excluded because they have no definitions.
        foreach ($match in [regex]::Matches($rhs, '%[\w.]+')) {
            if ($definitions.ContainsKey($match.Value)) { $pending.Push($match.Value) }
        }
    }
    $valid = $valid -and $rsqrt -eq 1 -and $casts -eq 4 -and $products -ge 35 -and
        $adds -ge 15 -and $subtractions -ge 6
    $dxilHash = (Get-FileHash -LiteralPath $DxilPath -Algorithm SHA256).Hash
    $dumpHash = (Get-FileHash -LiteralPath $DumpPath -Algorithm SHA256).Hash
    $review = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'prop-position-reviewed-profile.json') -Raw | ConvertFrom-Json
    $matches = @($review.reviewedShaders | Where-Object {
        $_.output -ceq $OutputName -and $_.sha256 -ceq $dxilHash -and $_.dumpSha256 -ceq $dumpHash
    })
    $admitted = $valid -and $review.profile -ceq 'prop-position-scalar-v1' -and $matches.Count -eq 1
    return [ordered]@{ profile = 'prop-position-scalar-v1'; admitted = $admitted;
        backwardSliceValid = $valid; dumpSha256 = $dumpHash; sha256 = $dxilHash;
        rsqrt = $rsqrt; signedConversions = $casts; products = $products;
        additions = $adds; subtractions = $subtractions; positionStores = $stores }
}
