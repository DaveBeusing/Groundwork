[CmdletBinding()]
param(
 [Parameter(Mandatory)][string]$Etl,
 [Parameter(Mandatory)][ValidateRange(1,2147483647)][int]$TargetPid,
 [Parameter(Mandatory)][string]$ScopeLog,
 [Parameter(Mandatory)][string]$OutputDirectory,
 [ValidateRange(1,1000000000)][long]$ScopeQpcFrequency=10000000,
 [ValidateRange(1,5000000)][int]$MaximumEvents=5000000,
 [ValidateRange(1,1000000)][int]$MaximumAllocations=1000000,
 [ValidateRange(1,20000)][int]$MaximumScopes=20000,
 [switch]$AllowLegacyV1,
 [string]$PackageCacheRoot=(Join-Path ([Environment]::GetFolderPath('UserProfile')) '.nuget/packages'),
 [Parameter(Mandatory)][string]$ManifestPath
)
# Offline allocation correlation. Never starts a target, collector or symbol download.
$ErrorActionPreference='Stop'
$etlPath=(Resolve-Path -LiteralPath $Etl).ProviderPath
$logPath=(Resolve-Path -LiteralPath $ScopeLog).ProviderPath
if((Get-Item -LiteralPath $etlPath).Length -gt 2GB -or (Get-Item -LiteralPath $logPath).Length -gt 256MB){throw 'Input exceeds ETL 2GiB / scope-log 256MiB bounds'}
$out=[IO.Path]::GetFullPath($OutputDirectory)
if(![IO.Path]::IsPathFullyQualified($OutputDirectory)){throw 'Output must be an absolute fresh directory'}
if(Test-Path -LiteralPath $out){throw 'Output exists; refusing reuse'}
New-Item -ItemType Directory -Path $out -ErrorAction Stop | Out-Null
$trace=$null
$script:rawTuples=@{};$script:etlxTuples=@{}
function Close-TupleHashes($table){
 foreach($entry in $table.Values){
  if($null -ne $entry.hash){
   try {$entry.hash.Dispose()} finally {$entry.hash=$null}
  }
 }
}
try {
 $lib=Join-Path $PackageCacheRoot 'microsoft.diagnostics.tracing.traceevent/4.0.0/lib/netstandard2.0'
 $client=Join-Path $PackageCacheRoot 'microsoft.diagnostics.netcore.client/0.2.661903/lib/net8.0/Microsoft.Diagnostics.NETCore.Client.dll'
 $manifestPath=(Resolve-Path -LiteralPath $ManifestPath).ProviderPath
 [Reflection.Assembly]::LoadFrom($client) | Out-Null
 foreach($name in @('Microsoft.Diagnostics.FastSerialization.dll','Microsoft.Diagnostics.Tracing.TraceEvent.dll')){[Reflection.Assembly]::LoadFrom((Join-Path $lib $name)) | Out-Null}
 $provider=[guid]'8bc9e67b-ca34-4b9a-9442-8f75403f357b'
 $flags=[Reflection.BindingFlags]'NonPublic,Instance'
 $baseType=[Microsoft.Diagnostics.Tracing.TraceEventSource]
 $frequencyField=$baseType.GetField('_QPCFreq',$flags)
 $startField=$baseType.GetField('sessionStartTimeQPC',$flags)
 $endField=$baseType.GetField('sessionEndTimeQPC',$flags)
 if(!$frequencyField -or !$startField -or !$endField){throw 'Pinned TraceEvent clock schema unavailable'}
 function Add-Tuple($table,[int]$tid,[long]$qpc,[long]$size){
  if(!$table.ContainsKey($tid)){$table[$tid]=[pscustomobject]@{count=0;hash=[Security.Cryptography.IncrementalHash]::CreateHash([Security.Cryptography.HashAlgorithmName]::SHA256)}}
  $buffer=[byte[]]::new(20)
  [BitConverter]::GetBytes($qpc).CopyTo($buffer,0)
  [BitConverter]::GetBytes($tid).CopyTo($buffer,8)
  [BitConverter]::GetBytes($size).CopyTo($buffer,12)
  $table[$tid].hash.AppendData($buffer,0,20)
  $table[$tid].count++
 }
 function Finish-Tuples($table){
  $result=@{}
  try {
   foreach($tid in $table.Keys){$result[$tid]=[pscustomobject]@{count=$table[$tid].count;sha256=[Convert]::ToHexString($table[$tid].hash.GetHashAndReset())}}
   return $result
  } finally {Close-TupleHashes $table}
 }
 $script:rawEvents=0;$script:rawAllocations=0
 $raw=[Microsoft.Diagnostics.Tracing.ETWTraceEventSource]::new($etlPath)
 try {
  $raw.Dynamic.AddDynamicProvider([Microsoft.Diagnostics.Tracing.Parsers.ProviderManifest]::new($manifestPath),$true) | Out-Null
  $raw.Dynamic.add_All([Action[Microsoft.Diagnostics.Tracing.TraceEvent]]{param($ignored)})
  $rawHandler=[Action[Microsoft.Diagnostics.Tracing.TraceEvent]]{param($e)
   $script:rawEvents++
   if($script:rawEvents -gt $MaximumEvents){throw 'Raw event cap reached'}
   if($e.ProcessID -ne $TargetPid -or $e.ProviderGuid -ne $provider -or [int]$e.ID -ne 1){return}
   if($e.Version -ne 4 -or $e.PointerSize -ne 8){throw 'Expected calibrated x64 ObjectAllocation v4 schema'}
   $script:rawAllocations++
   if($script:rawAllocations -gt $MaximumAllocations){throw 'Raw allocation cap reached'}
   $rawSize=$e.PayloadByName('Size');if($null -eq $rawSize){throw 'Raw allocation payload was not decoded'}
   Add-Tuple $script:rawTuples $e.ThreadID $e.TimeStampQPC ([long]$rawSize)
  }
  $raw.add_AllEvents($rawHandler)
  $raw.GetType().GetMethod('Process',[Type[]]@()).Invoke($raw,@()) | Out-Null
  $rawLost=$raw.EventsLost
  $frequency=[long]$frequencyField.GetValue($raw)
  $startQpc=[long]$startField.GetValue($raw);$endQpc=[long]$endField.GetValue($raw)
 } finally {$raw.Dispose()}
 $rawDigests=Finish-Tuples $script:rawTuples
 if($rawLost -ne 0){throw "Raw trace reports $rawLost lost events"}
 if($frequency -ne $ScopeQpcFrequency){throw "Clock mismatch: ETL=$frequency scope=$ScopeQpcFrequency"}
 $scopes=[Collections.Generic.List[object]]::new()
 $lineNumber=0;$header=$null
 foreach($line in [IO.File]::ReadLines($logPath)){
  $lineNumber++
  if($line.StartsWith('PROP ALLOCATION TRACE ')){if($null -ne $header){throw 'Duplicate trace header'};$header=$line.Substring(22)|ConvertFrom-Json;continue}
  if(!$line.StartsWith('PROP ALLOCATION SCOPE ')){continue}
  if($scopes.Count -ge $MaximumScopes -or $line.Length -gt 4096){throw 'Scope count/line-size cap reached'}
  $row=$line.Substring(22) | ConvertFrom-Json
  foreach($key in @('sequence','scope','tid','startQpc','endQpc','bytes','measured')){if($null -eq $row.PSObject.Properties[$key]){throw "Missing $key in scope line $lineNumber"}}
  foreach($key in @('sequence','tid','startQpc','endQpc','bytes')){if($row.$key -isnot [long] -and $row.$key -isnot [int] -and $row.$key -isnot [System.Numerics.BigInteger]){throw "Nonintegral $key in scope line $lineNumber"}}
  if([long]$row.sequence -lt 0 -or [long]$row.tid -le 0 -or [long]$row.tid -gt [int]::MaxValue -or [long]$row.startQpc -le 0 -or [long]$row.endQpc -lt [long]$row.startQpc -or [long]$row.bytes -lt 0 -or ($row.scope -isnot [string] -and $row.scope -isnot [int] -and $row.scope -isnot [long]) -or ([string]$row.scope).Length -gt 128 -or ([string]$row.scope).Length -eq 0 -or $row.measured -isnot [bool]){throw "Invalid scope line $lineNumber"}
  $scopes.Add([pscustomobject]@{line=$lineNumber;sequence=[long]$row.sequence;scope=[string]$row.scope;measured=[bool]$row.measured;tid=[int]$row.tid;startQpc=[long]$row.startQpc;endQpc=[long]$row.endQpc;bytes=[long]$row.bytes})
 }
 if($scopes.Count -eq 0){throw 'No allocation scopes in log'}
 if($null -eq $header){throw 'Missing trace header: cannot prove count/drop/clock identity'}
 foreach($key in @('pid','qpcFrequency','count','dropped','pending')){if($null -eq $header.PSObject.Properties[$key]){throw "Missing trace header $key"}}
 foreach($key in @('pid','qpcFrequency','count','dropped')){if($header.$key -isnot [long] -and $header.$key -isnot [int]){throw "Nonintegral header $key"}}
 if($header.pid -ne $TargetPid -or $header.qpcFrequency -ne $frequency -or $header.count -ne $scopes.Count -or $header.dropped -ne 0 -or $header.pending -isnot [bool] -or $header.pending -ne $false){throw 'Trace header identity/count/drop/pending/clock contract failed'}
 $traceVersion=1
 $completionHash=$null
 if($null -ne $header.PSObject.Properties['version']){
  if($header.version -isnot [int] -and $header.version -isnot [long]){throw 'Nonintegral trace version'}
  $traceVersion=[int]$header.version
 }
 if($traceVersion -eq 1){
  if(!$AllowLegacyV1){throw 'Legacy v1 requires explicit -AllowLegacyV1; it has no completion receipt'}
  $formatStatus='LEGACY_V1_EXPLICIT_NO_COMPLETION'
 } elseif($traceVersion -eq 2){
  $completePath=$logPath+'.complete'
  if(!(Test-Path -LiteralPath $completePath -PathType Leaf) -or (Get-Item -LiteralPath $completePath).Length -gt 8192){throw 'Missing/oversized v2 completion receipt'}
  $completion=Get-Content -LiteralPath $completePath -Raw|ConvertFrom-Json
  foreach($key in @('version','pid','count','sha256')){if($null -eq $completion.PSObject.Properties[$key]){throw "Missing completion $key"}}
  foreach($key in @('version','pid','count')){if($completion.$key -isnot [int] -and $completion.$key -isnot [long]){throw "Nonintegral completion $key"}}
  if($completion.version -ne 2 -or $completion.pid -ne $TargetPid -or $completion.count -ne $scopes.Count -or $completion.sha256 -isnot [string] -or $completion.sha256 -notmatch '\A[0-9a-fA-F]{64}\z' -or $completion.sha256 -ine (Get-FileHash -LiteralPath $logPath -Algorithm SHA256).Hash){throw 'Completion version/PID/count/trace digest mismatch'}
  $completionHash=(Get-FileHash -LiteralPath $completePath -Algorithm SHA256).Hash
  $formatStatus='V2_COMPLETION_VERIFIED'
 } else {throw 'Unsupported allocation trace version'}
 $options=[Microsoft.Diagnostics.Tracing.Etlx.TraceLogOptions]::new()
 $options.LocalSymbolsOnly=$true;$options.KeepAllEvents=$true;$options.MaxEventCount=$MaximumEvents+1
 $options.ExplicitManifestDir=Split-Path -Parent $manifestPath
 $options.ConversionLogName=Join-Path $out 'conversion.log'
 $etlxPath=[Microsoft.Diagnostics.Tracing.Etlx.TraceLog]::CreateFromEventTraceLogFile($etlPath,(Join-Path $out 'trace.etlx'),$options,$null)
 $trace=[Microsoft.Diagnostics.Tracing.Etlx.TraceLog]::new($etlxPath)
 if($trace.EventsLost -ne 0 -or $trace.EventCount -ge $MaximumEvents+1){throw 'ETLX reports loss or conversion cap'}
 if([long]$frequencyField.GetValue($trace) -ne $frequency){throw 'ETLX clock frequency changed'}
 $script:eventsByThread=@{};$script:stacks=@{};$script:allocationIndex=0;$script:noStack=0
 $source=$trace.Events.GetSource()
 $source.Dynamic.AddDynamicProvider([Microsoft.Diagnostics.Tracing.Parsers.ProviderManifest]::new($manifestPath),$true) | Out-Null
 $null=$source.Clr
 $handler=[Action[Microsoft.Diagnostics.Tracing.TraceEvent]]{param($e)
  if($e.ProcessID -ne $TargetPid -or $e.ProviderGuid -ne $provider -or [int]$e.ID -ne 1){return}
  if(++$script:allocationIndex -gt $MaximumAllocations){throw 'ETLX allocation cap reached'}
  $tid=$e.ThreadID;$qpc=[long]$e.TimeStampQPC;$decodedSize=$e.PayloadByName('Size');if($null -eq $decodedSize){throw 'ETLX allocation payload was not decoded'};$size=[long]$decodedSize
  Add-Tuple $script:etlxTuples $tid $qpc $size
  $stack=[Microsoft.Diagnostics.Tracing.Etlx.TraceLogExtensions]::CallStack($e)
  $stackId=-1
  if($null -ne $stack){
   $stackId=[int]$stack.CallStackIndex
   if(!$script:stacks.ContainsKey($stackId)){
    if($script:stacks.Count -ge 20000){throw 'Unique stack cap reached'}
    $frames=[Collections.Generic.List[string]]::new()
    while($null -ne $stack -and $frames.Count -lt 100){$name=$stack.CodeAddress.FullMethodName;if(!$name){$name=$stack.CodeAddress.ModuleName+'!0x'+$stack.CodeAddress.Address.ToString('x')};$frames.Add($name);$stack=$stack.Caller}
    $script:stacks[$stackId]=[pscustomobject]@{id=$stackId;truncated=($null -ne $stack);frames=$frames.ToArray()}
   }
  } else {$script:noStack++}
  if(!$script:eventsByThread.ContainsKey($tid)){$script:eventsByThread[$tid]=[Collections.Generic.List[object]]::new()}
  $list=$script:eventsByThread[$tid]
  if($list.Count -gt 0 -and $list[$list.Count-1].qpc -gt $qpc){throw 'Allocation timestamps are not ordered per thread'}
  $list.Add([pscustomobject]@{index=$script:allocationIndex;tid=$tid;qpc=$qpc;rawBytes=$size;aligned8Bytes=(($size+7L) -band -8L);stackId=$stackId})
 }
 $source.add_AllEvents($handler)
 $source.GetType().GetMethod('Process',[Type[]]@()).Invoke($source,@()) | Out-Null
 $etlxDigests=Finish-Tuples $script:etlxTuples
 if($script:allocationIndex -ne $script:rawAllocations -or $rawDigests.Count -ne $etlxDigests.Count){throw 'Raw/ETLX allocation counts differ'}
 foreach($tid in $rawDigests.Keys){if(!$etlxDigests.ContainsKey($tid) -or $rawDigests[$tid].count -ne $etlxDigests[$tid].count -or $rawDigests[$tid].sha256 -cne $etlxDigests[$tid].sha256){throw "Raw/ETLX timestamp/TID/size sequence differs on thread $tid"}}
 $results=[Collections.Generic.List[object]]::new();$visits=0;$outside=0
 foreach($scope in $scopes){
  $list=$script:eventsByThread[$scope.tid];$matches=[Collections.Generic.List[object]]::new();$groups=@{};[long]$rawSum=0;[long]$alignedSum=0
  if($null -ne $list){
   $lo=0;$hi=$list.Count
   while($lo -lt $hi){$mid=($lo+$hi) -shr 1;if($list[$mid].qpc -lt $scope.startQpc){$lo=$mid+1}else{$hi=$mid}}
   for($i=$lo;$i -lt $list.Count -and $list[$i].qpc -le $scope.endQpc;$i++){
    if(++$visits -gt 5000000){throw 'Scope-match visit cap reached'}
    $a=$list[$i];$matches.Add($a);$rawSum+=$a.rawBytes;$alignedSum+=$a.aligned8Bytes
    if(!$groups.ContainsKey($a.stackId)){$groups[$a.stackId]=[pscustomobject]@{stackId=$a.stackId;count=0;rawBytes=0L;aligned8Bytes=0L}}
    $groups[$a.stackId].count++;$groups[$a.stackId].rawBytes+=$a.rawBytes;$groups[$a.stackId].aligned8Bytes+=$a.aligned8Bytes
   }
  }
  $outOfRange=$scope.startQpc -lt $startQpc -or $scope.endQpc -gt $endQpc
  if($outOfRange){$outside++}
  $relation=if($outOfRange){'OUTSIDE_TRACE_COVERAGE'}elseif($scope.bytes -eq 0 -and $matches.Count -eq 0){'ZERO_COUNTER_NO_CALLBACK_OBSERVED'}elseif($matches.Count -eq 0){'NONZERO_COUNTER_NO_CALLBACK_OBSERVED'}elseif($alignedSum -eq $scope.bytes){'ALIGNED_SUM_MATCH'}else{'COUNTER_CALLBACK_SUM_DIFFERS'}
  $results.Add([pscustomobject]@{line=$scope.line;sequence=$scope.sequence;scope=$scope.scope;measured=$scope.measured;tid=$scope.tid;startQpc=$scope.startQpc;endQpc=$scope.endQpc;counterBytes=$scope.bytes;relation=$relation;allocationCount=$matches.Count;rawBytes=$rawSum;aligned8Bytes=$alignedSum;stackSummary=@($groups.Values);allocations=$matches.ToArray()})
 }
 $overlapCount=0
 foreach($group in ($scopes | Group-Object tid)){[long]$previousEnd=0;foreach($s in ($group.Group | Sort-Object startQpc,endQpc)){if($s.startQpc -le $previousEnd){$overlapCount++};$previousEnd=[Math]::Max($previousEnd,$s.endQpc)}}
 $results.ToArray() | ConvertTo-Json -Depth 9 | Set-Content -LiteralPath (Join-Path $out 'scopes.json')
 @($script:stacks.Values) | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $out 'stacks.json')
 $report=[ordered]@{status=if($outside -eq 0 -and $script:noStack -eq 0 -and $overlapCount -eq 0 -and @($script:stacks.Values | Where-Object truncated).Count -eq 0){'PASSED'}else{'BLOCKED'};scope='Offline correlation coverage only; not performance acceptance or proof of counter cause';targetPid=$TargetPid;qpcFrequency=$frequency;traceStartQpc=$startQpc;traceEndQpc=$endQpc;rawEvents=$script:rawEvents;etlxEvents=$trace.EventCount;rawEventsLost=$rawLost;etlxEventsLost=$trace.EventsLost;rawEtlxAllocationTuplesIdentical=$true;allocationEvents=$script:allocationIndex;missingAllocationStacks=$script:noStack;uniqueStacks=$script:stacks.Count;truncatedStacks=@($script:stacks.Values | Where-Object truncated).Count;traceHeader=$header;traceFormat=$formatStatus;completionReceiptSha256=$completionHash;scopes=$scopes.Count;measuredFlagScopes=@($scopes | Where-Object measured).Count;nonzeroMeasuredFlagScopes=@($scopes | Where-Object {$_.measured -and $_.bytes -gt 0}).Count;nonzeroCounterScopes=@($scopes | Where-Object bytes -gt 0).Count;outsideTraceScopes=$outside;overlappingScopes=$overlapCount;intervalPolicy='Inclusive QPC bounds; overlapping scopes independently count events, so do not sum them';relations=@($results | Group-Object relation | Select-Object Name,Count);caps=@{events=$MaximumEvents;allocations=$MaximumAllocations;scopes=$MaximumScopes;stackDepth=100;uniqueStacks=20000;matchVisits=5000000};etlSha256=(Get-FileHash -LiteralPath $etlPath).Hash;scopeLogSha256=(Get-FileHash -LiteralPath $logPath).Hash;analyzerSha256=(Get-FileHash -LiteralPath $PSCommandPath).Hash;privacy='Raw ETL can contain unrelated process/module metadata; export only vetted target scope/stack records';productionQualified=$false;defaultActivation=$false}
 $report | ConvertTo-Json -Depth 7 | Set-Content -LiteralPath (Join-Path $out 'summary.json')
 $report | ConvertTo-Json -Depth 7
} catch {
 [pscustomobject]@{status='BLOCKED';error=$_.Exception.Message;detail=$_.ScriptStackTrace;productionQualified=$false;defaultActivation=$false} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $out 'failure.json')
 throw
} finally {
 try {if($null -ne $trace){$trace.Dispose()}}
 finally {
  try {Close-TupleHashes $script:rawTuples}
  finally {Close-TupleHashes $script:etlxTuples}
 }
}




