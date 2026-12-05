[CmdletBinding()]
param([string]$AnalyzerPath=(Join-Path $PSScriptRoot 'Analyze-AllocationScopes.ps1'))

# Exercise the actual decoder helpers and outer finally without loading ETL,
# profiler dependencies, native renderers or a collector.
$ErrorActionPreference='Stop'
$tokens=$null;$errors=$null
$ast=[Management.Automation.Language.Parser]::ParseFile((Resolve-Path -LiteralPath $AnalyzerPath).ProviderPath,[ref]$tokens,[ref]$errors)
if($errors){throw 'Analyzer syntax errors'}
foreach($name in @('Add-Tuple','Finish-Tuples','Close-TupleHashes')){
 $definitions=@($ast.FindAll({param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name},$true))
 if($definitions.Count -eq 1){. ([scriptblock]::Create($definitions[0].Extent.Text))}
 elseif($name -ne 'Close-TupleHashes' -or $definitions.Count -gt 1){throw "Missing unique helper $name"}
}
$main=@($ast.EndBlock.Statements | Where-Object {$_ -is [Management.Automation.Language.TryStatementAst]})
if($main.Count -ne 1 -or $null -eq $main[0].Finally){throw 'Missing unique decoder cleanup'}
$text=$main[0].Finally.Extent.Text
$cleanup=[scriptblock]::Create($text.Substring(1,$text.Length-2))

class FailingCleanupTrace : System.IDisposable {
 [bool]$Disposed
 [void]Dispose(){ $this.Disposed=$true;throw [IO.IOException]::new('injected trace disposal failure') }
}
function Reset-Tuples {
 $script:rawTuples=@{};$script:etlxTuples=@{};$script:trace=$null
}
function Assert-Closed($hashes){
 foreach($hash in $hashes){
  $closed=$false
  try {$hash.AppendData([byte[]]@(1))}
  catch {if($_.Exception.GetBaseException() -is [ObjectDisposedException]){$closed=$true}else{throw}}
  if(!$closed){throw 'IncrementalHash remained usable after decoder cleanup'}
 }
}

# Abort before Finish-Tuples, as in raw parse/cap failure.
Reset-Tuples
Add-Tuple $script:rawTuples 7 11 80
Add-Tuple $script:rawTuples 9 12 88
$held=@($script:rawTuples.Values | ForEach-Object hash)
$caught=$null
try {throw [IO.InvalidDataException]::new('injected raw cap failure')}
catch {$caught=$_}
finally {& $cleanup}
if($caught.Exception.Message -ne 'injected raw cap failure'){throw 'Original raw failure changed'}
Assert-Closed $held

# Raw digest succeeds, then converted parsing aborts with several open hashes.
Reset-Tuples
Add-Tuple $script:rawTuples 7 11 80
$rawHash=$script:rawTuples[7].hash
$digest=Finish-Tuples $script:rawTuples
$bytes=[byte[]]::new(20)
[BitConverter]::GetBytes([long]11).CopyTo($bytes,0)
[BitConverter]::GetBytes([int]7).CopyTo($bytes,8)
[BitConverter]::GetBytes([long]80).CopyTo($bytes,12)
if($digest[7].count -ne 1 -or $digest[7].sha256 -cne [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes))){throw 'Successful tuple digest changed'}
Add-Tuple $script:etlxTuples 7 11 80
Add-Tuple $script:etlxTuples 9 12 88
$held=@($rawHash)+@($script:etlxTuples.Values | ForEach-Object hash)
try {throw [IO.InvalidDataException]::new('injected converted parse failure')}
catch {if($_.Exception.Message -ne 'injected converted parse failure'){throw}}
finally {& $cleanup}
Assert-Closed $held

# A partially failed digest finalization also drains remaining entries.
Reset-Tuples
Add-Tuple $script:rawTuples 7 11 80
Add-Tuple $script:rawTuples 9 12 88
$held=@($script:rawTuples.Values | ForEach-Object hash)
$script:rawTuples[7].hash.Dispose()
$failed=$false
try {$null=Finish-Tuples $script:rawTuples}
catch {if($_.Exception.GetBaseException() -is [ObjectDisposedException]){$failed=$true}else{throw}}
finally {& $cleanup}
if(!$failed){throw 'Injected finalization failure was not observed'}
Assert-Closed $held

# Trace disposal failure must not prevent either dictionary from draining.
Reset-Tuples
Add-Tuple $script:rawTuples 7 11 80
Add-Tuple $script:etlxTuples 9 12 88
$held=@($script:rawTuples.Values | ForEach-Object hash)+@($script:etlxTuples.Values | ForEach-Object hash)
$script:trace=[FailingCleanupTrace]::new()
$failed=$false
try {& $cleanup}
catch {if($_.Exception.GetBaseException() -is [IO.IOException]){$failed=$true}else{throw}}
if(!$failed -or !$script:trace.Disposed){throw 'Injected trace disposal failure was not observed'}
Assert-Closed $held

# Repeated cleanup is harmless and still preserves the successful digest.
$script:trace=$null
& $cleanup
Write-Output 'PASSED: tuple hash cleanup, four exceptional paths and repeated cleanup; digest unchanged.'
