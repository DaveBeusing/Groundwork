# Consumed by Build-D3D12Shaders.ps1. One job builds, tests and packs the same shaders several times.
# A receipt beside the output names the inputs and the content of every output file. Only an exact match is reused.
function Get-ShaderInputKey([string[]] $Files, [string[]] $Settings) {
    $lines = @($Files | ForEach-Object { "$(Split-Path -Leaf $_) $((Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash)" } | Sort-Object -CaseSensitive)
    $text = ($lines + $Settings) -join "`n"
    [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($text)))
}

function Test-ShaderReceipt([string] $Directory, [string] $Key) {
    $receipt = Join-Path $Directory 'shaders.receipt'
    if (!(Test-Path -LiteralPath $receipt -PathType Leaf)) { return $false }
    $lines = @(Get-Content -LiteralPath $receipt)
    if ($lines.Count -lt 2 -or $lines[0] -cne $Key) { return $false }
    foreach ($line in $lines | Select-Object -Skip 1) {
        if ($line -cnotmatch '^([0-9A-F]{64}) (\S+)$') { return $false }
        $file = Join-Path $Directory $Matches[2]
        if (!(Test-Path -LiteralPath $file -PathType Leaf)) { return $false }
        if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -cne $Matches[1]) { return $false }
    }
    $true
}

function Remove-ShaderReceipt([string] $Directory) {
    $receipt = Join-Path $Directory 'shaders.receipt'
    if (Test-Path -LiteralPath $receipt) { Remove-Item -LiteralPath $receipt -Force }
}

function Write-ShaderReceipt([string] $Directory, [string] $Key, [string[]] $Names) {
    $lines = @($Names | ForEach-Object { "$((Get-FileHash -LiteralPath (Join-Path $Directory $_) -Algorithm SHA256).Hash) $_" })
    @($Key) + $lines | Set-Content -LiteralPath (Join-Path $Directory 'shaders.receipt') -Encoding utf8NoBOM
}
