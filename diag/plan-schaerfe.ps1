param([string[]]$Only,[int]$Budget=480,[switch]$DryRun,[string]$Busy="WorldsYetUnseen*,OrbitGroupProbe,PresentMon,PresentMon-*,Forgeline*",[double]$MaxWait=15)
# One retry after 60 s without input; the second real input stops everything. The budget counts foreground seconds over all calls.
$O=Split-Path $PSScriptRoot; $probe="$PSScriptRoot\probe-bin\probe.exe"; $log="$O\plan.log"; $spent="$O\spielzeit.txt"
function Exe($b){ "$O\$b\artifacts\bin\WorldsYetUnseen.Client\release\WorldsYetUnseen.Client.exe" }
function L($s){ $l="$(Get-Date -f HH:mm:ss) $s"; Write-Host $l; Add-Content $log $l }
$heute='2073600'; $mittel='3686400'; $voll='11059200'
function R($n,$px){ @{n=$n;b='S';v='layers-fair';m='messung';g=12;d=1;est=65;e=@{PROBE_MAX='1';GROUNDWORK_DIAG_SCENE_PIXELS=$px}} }
# A-B-C-C-B-A, so that a warm GPU does not favour one size.
$runs=@((R '1-heute-a' $heute),(R '2-mittel-a' $mittel),(R '3-voll-a' $voll),(R '4-voll-b' $voll),(R '5-mittel-b' $mittel),(R '6-heute-b' $heute))
if($Only){ $Only=$Only -split ","; $runs=@($runs|?{$_.n -in $Only}) }
function Busy { @(Get-Process ($Busy -split ",") -EA 0) }
function Ready { $t0=Get-Date; $told=''
 while($true){ $own=Busy; $g=[int](nvidia-smi --query-gpu=utilization.gpu --format=csv,noheader,nounits)
  if(!$own -and $g -le 25){ return $true }
  $why=if($own){"laeuft: $($own.ProcessName -join ',')"}else{"GPU $g%"}; if($why -ne $told -and ($own -or !$told)){ L "warte, $why"; $told=$why }
  if(((Get-Date)-$t0).TotalMinutes -ge $MaxWait){ L "STOPP: $MaxWait min belegt, $why"; return $false }; Start-Sleep 2 } }
if($DryRun){ $runs|%{"$($_.n) exe=$(Test-Path (Exe $_.b))"}; $r=@(Ready); "probe=$(Test-Path $probe) ready: Anzahl=$($r.Count) Typ=$($r[0].GetType().Name) Wert=$($r[0])"; exit 0 }
$fg=if(Test-Path $spent){[double]::Parse((Get-Content $spent),[Globalization.CultureInfo]::InvariantCulture)}else{0.0}
$aborts=if(Test-Path "$O\abbrueche.txt"){[int](Get-Content "$O\abbrueche.txt")}else{0}; $need=60
foreach($r in $runs){ for($try=0;$try -lt 2;$try++){
  if($fg+$r.est -gt $Budget){ L "AUSGELASSEN Zeitbudget: $($r.n) (bisher $([int]$fg) s)"; break }
  if(!(Ready)){ exit 8 }
  $seen=@(& $probe watch $need 600); $wrc=$LASTEXITCODE; $seen|%{ L "  $_" }; if($wrc -ne 0){ L 'STOPP: keine Ruhe'; exit 9 }
  if($need -eq 4 -and ($seen -match 'foreign')){ L 'Eingabe zwischen den Laeufen, warte auf 60 s Ruhe'; $seen=@(& $probe watch 60 600); $wrc=$LASTEXITCODE; $seen|%{ L "  $_" }; if($wrc -ne 0){ L 'STOPP: keine Ruhe'; exit 9 } }
  $need=4; if(Busy){ L 'STOPP: anderes Spiel gestartet'; exit 8 }
  $out="$O\$($r.n)$(if($try){'-wdh'})"; New-Item -ItemType Directory -Force $out | Out-Null; $stop="$out\stopp"
  $smp=Start-Process pwsh -WindowStyle Hidden -PassThru -ArgumentList '-NoProfile','-File',"$PSScriptRoot\gpuzeit.ps1",'-Out',"$out\gpuzeit.csv",'-Stop',$stop
  $env:PROBE_WP13='1'; $env:WYU_DIAG_GPU="$out\gpu-je-bild.csv"; $env:GROUNDWORK_DIAG_PASSES="$out\paesse.csv"; $env:WYU_DIAG_DISTANT="$($r.d)"; foreach($k in $r.e.Keys){ Set-Item "env:$k" $r.e[$k] }; $fly=if($r.f -eq 0 -and $r.ContainsKey('f')){0}else{1}
  L "START $($r.n) Stand $($r.b) $($r.v) $($r.m) fern=$($r.d) try=$try"
  & $probe (Exe $r.b) $r.v $out $fly $r.g $r.m | Out-File "$out\konsole.txt"; $rc=$LASTEXITCODE
  $env:PROBE_WP13=$null; $env:WYU_DIAG_GPU=$null; $env:GROUNDWORK_DIAG_PASSES=$null; $env:WYU_DIAG_DISTANT=$null; foreach($k in $r.e.Keys){ Remove-Item "env:$k" }
  $k=Get-Content "$out\konsole.txt"; $e=@($k|?{$_ -match '^([\d.]+) (client exit code|closed|STILL OPEN)'})|select -Last 1; $sec=[double]::Parse((-split $(if($e){$e}else{'60'}))[0],[Globalization.CultureInfo]::InvariantCulture)
  $fg+=$sec; [string]::Format([Globalization.CultureInfo]::InvariantCulture,'{0:F1}',$fg) | Set-Content $spent; New-Item -ItemType File -Force $stop | Out-Null; [void]$smp.WaitForExit(10000)
  $other=@(Get-Process Forgeline* -EA 0); if($other){ L "STOERUNG: ForgeLine laeuft jetzt" }
  L ("ENDE rc={0} {1:F0}s, Spielzeit gesamt {2:F0} s" -f $rc,$sec,$fg)
  if($rc -eq 3){ L 'STOPP: Spiel laesst sich nicht schliessen'; exit 3 }
  if($rc -eq 0){ $rows=@(Get-Content "$out\paesse.csv" -EA 0|?{$_ -match ';\d+x\d+;\d+x\d+;1;1;'}); $px=if($rows){ $w=($rows[-1] -split ';')[2] -split 'x'; [long]$w[0]*[long]$w[1] }else{0}; $want=[Math]::Min([long]$r.e.GROUNDWORK_DIAG_SCENE_PIXELS,5120L*2054)
    L "Pruefung: $($rows.Count) Bilder mit Wolken, gezeichnet $px Pixel, erwartet etwa $want"; if($rows.Count -lt 100 -or [Math]::Abs($px-$want) -gt .05*$want){ L 'STOPP: Bildgroesse oder Wolken stimmen nicht'; exit 5 } }
  if($rc -eq 0){ break }
  if($rc -eq 7){ $aborts++; Set-Content "$O\abbrueche.txt" $aborts; $need=60; if($aborts -ge 2){ L 'STOPP: erneut echte Eingabe'; exit 7 } } else { L 'STOPP: Lauf fehlgeschlagen'; exit $rc }
 } }
L 'FERTIG'; exit 0
