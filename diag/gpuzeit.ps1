param([string]$Out,[string]$Stop)
# Samples the accumulated GPU engine time of the game process (Windows counter, no admin rights) once per second.
# Columns: seconds since process start, 100 ns GPU time per engine type, query cost in ms.
$p=$null; $t0=Get-Date
while(!$p){ $p=Get-Process WorldsYetUnseen.Client -EA 0 | Select-Object -First 1; if(!$p){ if((Test-Path $Stop) -or ((Get-Date)-$t0).TotalSeconds -gt 60){exit 1}; Start-Sleep -Milliseconds 100 } }
$start=$p.StartTime.ToFileTimeUtc(); $like="pid_$($p.Id)_%"
"sek;3d;compute;kosten_ms" | Set-Content $Out
while(!(Test-Path $Stop) -and !$p.HasExited){
  $sw=[Diagnostics.Stopwatch]::StartNew()
  $c=@(Get-CimInstance -Query "SELECT Name,RunningTime,Timestamp_Sys100NS FROM Win32_PerfRawData_GPUPerformanceCounters_GPUEngine WHERE Name LIKE '$like'" -EA 0)
  if($c){ $d=($c|?{$_.Name -like '*engtype_3D'}|measure RunningTime -Sum).Sum; $k=($c|?{$_.Name -like '*engtype_Compute*'}|measure RunningTime -Sum).Sum
    [string]::Format([Globalization.CultureInfo]::InvariantCulture,"{0:F4};{1:F0};{2:F0};{3:F0}",(($c[0].Timestamp_Sys100NS-$start)/1e7),[double]$d,[double]$k,$sw.Elapsed.TotalMilliseconds) | Add-Content $Out }
  $r=1000-$sw.ElapsedMilliseconds; if($r -gt 0){Start-Sleep -Milliseconds $r}
}
