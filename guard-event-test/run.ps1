# Throwaway test. Changes the firewall of the machine it runs on: only for a disposable runner.
param([string]$Exe,[int]$Part)
$ErrorActionPreference='Continue'
if(-not $env:GITHUB_ACTIONS){throw 'only for a GitHub runner'}
$ch='Microsoft-Windows-Windows Firewall With Advanced Security/Firewall'
$dir='C:\GuardTest'; $reg='HKLM:\SOFTWARE\DukouTest'
New-Item -ItemType Directory -Force $dir | Out-Null
New-Item -Force $reg | Out-Null
$remote='0.0.0.0-126.255.255.255,128.0.0.0-255.255.255.255,::2-ffff:ffff:ffff:ffff:ffff:ffff:ffff:ffff'
$target="$dir\Target.exe"; $guard="$dir\bin\GuardProbe.exe"
Copy-Item -Recurse -Force (Split-Path $Exe) "$dir\bin"
$pol=New-Object -ComObject HNetCfg.FwPolicy2
function Say($s){Write-Host "$((Get-Date).ToUniversalTime().ToString('HH:mm:ss.fff')) $s"}
function Head($s){Write-Host '';Write-Host "=== $s ==="}
function Key($i){'Dukou-TEST{0:D20}' -f $i}
function Add-Rule($k,$app=$target){$r=New-Object -ComObject HNetCfg.FWRule;$r.Name=$k;$r.ApplicationName=$app;$r.Direction=2;$r.Protocol=256;$r.RemoteAddresses=$remote;$r.Action=0;$r.Profiles=7;$r.Enabled=$true;$pol.Rules.Add($r)}
function Get-Rule($k){try{$pol.Rules.Item($k)}catch{$null}}
function Good($k){$r=Get-Rule $k;$r -and $r.Enabled -and $r.Action -eq 0 -and $r.RemoteAddresses -like '*126.255.255.255*'}
function LastId{$e=Get-WinEvent -LogName $ch -MaxEvents 1 -EA SilentlyContinue;if($e){$e.RecordId}else{0}}
function NewEvents($after){Get-WinEvent -FilterXPath "*[System[EventRecordID>$after]]" -LogName $ch -Oldest -EA SilentlyContinue}
function EvData($e,$n){([xml]$e.ToXml()).Event.EventData.Data|?{$_.Name -eq $n}|%{$_.'#text'}}
function GuardLines{if(Test-Path "$dir\guard.log"){@(Get-Content "$dir\guard.log")}else{@()}}
function WaitGood($k,$ms){$sw=[Diagnostics.Stopwatch]::StartNew();while($sw.ElapsedMilliseconds -lt $ms){if(Good $k){return $sw.ElapsedMilliseconds};Start-Sleep -Milliseconds 10};-1}

Head 'machine'
$os=Get-CimInstance Win32_OperatingSystem; Say "$($os.Caption) $($os.Version) $env:PROCESSOR_ARCHITECTURE cpus=$env:NUMBER_OF_PROCESSORS"
Say "firewall enabled: domain=$($pol.FirewallEnabled(1)) private=$($pol.FirewallEnabled(2)) public=$($pol.FirewallEnabled(4)); rules=$(@($pol.Rules).Count)"
$l=Get-WinEvent -ListLog $ch; Say "log enabled=$($l.IsEnabled) max=$($l.MaximumSizeInBytes) mode=$($l.LogMode) records=$($l.RecordCount)"
if(-not ($pol.FirewallEnabled(1) -and $pol.FirewallEnabled(2) -and $pol.FirewallEnabled(4))){Set-NetFirewallProfile -All -Enabled True; Say 'turned the firewall on for this test'}

Head 'A. which event each change leaves'
$k=Key 1; $ops=[ordered]@{
 'add/com'={Add-Rule $k}
 'disable/com'={$r=Get-Rule $k;$r.Enabled=$false}
 'allow/com'={$r=Get-Rule $k;$r.Action=1}
 'remote/com'={$r=Get-Rule $k;$r.RemoteAddresses='10.0.0.1'}
 'disable/netsh'={netsh advfirewall firewall set rule name=$k new enable=no | Out-Null}
 'disable/powershell'={Set-NetFirewallRule -DisplayName $k -Enabled False}
 'delete/com'={$pol.Rules.Remove($k)}
 'delete/netsh'={netsh advfirewall firewall delete rule name=$k | Out-Null}
 'delete/powershell'={Remove-NetFirewallRule -DisplayName $k}
}
$ids=@{}
foreach($n in $ops.Keys){
 if(Get-Rule $k){$pol.Rules.Remove($k)}
 if($n -ne 'add/com'){Add-Rule $k}
 Start-Sleep -Milliseconds 700; $b=LastId; & $ops[$n]; Start-Sleep -Milliseconds 1200
 $ev=@(NewEvents $b)
 foreach($e in $ev){$ids[[int]$e.Id]=1}
 Say ("{0,-20} -> {1}" -f $n,(($ev|%{"$($_.Id) rule='$(EvData $_ 'RuleName')' by='$(EvData $_ 'ModifyingApplication')'"}) -join ' | '))
}
if(Get-Rule $k){$pol.Rules.Remove($k)}
Say "ids seen: $(($ids.Keys|sort) -join ',')"
Add-Rule $k; Say "remote read back: $((Get-Rule $k).RemoteAddresses)"
$b=LastId; $pol.Rules.Remove($k); Start-Sleep 1
$e=@(NewEvents $b)[0]; if($e){Say "delete event xml: $($e.ToXml())"}

$sid='S-1-5-18'
function Register($name,$xpath,$policy,[switch]$minute){
 $trig=''
 if($xpath){$sub="<QueryList><Query Id=`"0`" Path=`"$ch`"><Select Path=`"$ch`">$([Security.SecurityElement]::Escape($xpath))</Select></Query></QueryList>"
  $trig+="<EventTrigger><Enabled>true</Enabled><Subscription>$([Security.SecurityElement]::Escape($sub))</Subscription></EventTrigger>"}
 if($minute){$trig+="<TimeTrigger><Repetition><Interval>PT1M</Interval></Repetition><StartBoundary>$((Get-Date).AddSeconds(5).ToString('s'))</StartBoundary><Enabled>true</Enabled></TimeTrigger>"}
 $x="<?xml version=`"1.0`" encoding=`"UTF-16`"?><Task version=`"1.2`" xmlns=`"http://schemas.microsoft.com/windows/2004/02/mit/task`"><Triggers>$trig</Triggers><Principals><Principal id=`"A`"><UserId>$sid</UserId><RunLevel>HighestAvailable</RunLevel></Principal></Principals><Settings><MultipleInstancesPolicy>$policy</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><StartWhenAvailable>true</StartWhenAvailable><ExecutionTimeLimit>PT1M</ExecutionTimeLimit><Priority>4</Priority><Enabled>true</Enabled></Settings><Actions Context=`"A`"><Exec><Command>$guard</Command><Arguments>guard $name</Arguments></Exec></Actions></Task>"
 try{Register-ScheduledTask -TaskName $name -Xml $x -Force -EA Stop|Out-Null;Say "registered $name"}catch{Say "REGISTER FAILED $name $_"}
}
function Drop($name){Unregister-ScheduledTask -TaskName $name -Confirm:$false -EA SilentlyContinue}
function Stats($v){$g=@($v|?{$_ -ge 0}|sort);if(!$g){return 'none came back'};"n=$($g.Count) missed=$(@($v|?{$_ -lt 0}).Count) min=$($g[0]) median=$($g[[int][math]::Floor(($g.Count-1)/2)]) max=$($g[-1]) ms"}
Set-ItemProperty $reg $k $target; & $guard guard warm
$idx='*[System[('+(($ids.Keys|sort|%{"EventID=$_"}) -join ' or ')+')]]'

if($Part -eq 1){
Head 'guard by itself, five runs, nothing to repair'
1..5|%{& $guard guard idle}; GuardLines|select -Last 6|%{Say $_}

Head 'B1. event trigger, refill time (from the call returning to the rule being back)'
Register 'GT1' $idx 'IgnoreNew'; Start-Sleep 3
foreach($n in 'delete/com','delete/netsh','delete/powershell','disable/com','allow/com','remote/com','disable/netsh','disable/powershell'){
 $v=@();$runs=@()
 foreach($i in 1..8){
  if(-not (Good $k)){& $guard guard manual;Start-Sleep 1}
  $c=(GuardLines).Count; & $ops[$n]; $v+=WaitGood $k 15000; Start-Sleep 2; $runs+=(GuardLines).Count-$c
 }
 Say ("{0,-20} {1}; guard runs per change: {2}; each: {3}" -f $n,(Stats $v),($runs -join ','),($v -join ','))
}
GuardLines|select -Last 6|%{Say $_}
Head 'B1b. does it settle: guard runs in 20 quiet seconds'
$c=(GuardLines).Count; Start-Sleep 20; Say "runs: $((GuardLines).Count-$c)"

Head 'B1c. unrelated rule changes wake it too'
$c=(GuardLines).Count; 1..3|%{New-NetFirewallRule -DisplayName "Other$_" -Direction Inbound -Action Block|Out-Null;Start-Sleep 2}; Say "3 unrelated adds -> $((GuardLines).Count-$c) guard runs"

}
if($Part -eq 2){
foreach($p in 'IgnoreNew','Queue','Parallel'){
 Head "B2. ten rules deleted in a row, policy $p"
 Drop 'GT1'; foreach($i in 1..10){Set-ItemProperty $reg (Key $i) $target}; & $guard guard manual; Start-Sleep 1
 Register 'GT1' $idx $p; Start-Sleep 3
 foreach($round in 1..3){
  $c=(GuardLines).Count
  foreach($i in 1..10){$pol.Rules.Remove((Key $i));Start-Sleep -Milliseconds 60}
  $sw=[Diagnostics.Stopwatch]::StartNew();do{Start-Sleep -Milliseconds 20;$m=@(1..10|?{-not (Good (Key $_))}).Count}while($m -and $sw.ElapsedMilliseconds -lt 15000)
  $t=$sw.ElapsedMilliseconds; Start-Sleep 4
  Say "round ${round}: still missing after 15 s: $m, all back in $t ms, guard runs $((GuardLines).Count-$c), our rules in the firewall now: $(@($pol.Rules|?{$_.Name -like 'Dukou-TEST*'}).Count) (10 expected)"
  if($m){& $guard guard manual;Start-Sleep 3}
 }
}
Drop 'GT1'; foreach($i in 2..10){Remove-ItemProperty $reg (Key $i);if(Get-Rule (Key $i)){$pol.Rules.Remove((Key $i))}}

}
if($Part -eq 3){
Head 'B3. filter that skips changes made by the guard itself'
Register 'GT3' ($idx+" and *[EventData[Data[@Name='ModifyingApplication']!='$guard']]") 'Queue'; Start-Sleep 3
$v=@();$runs=@();foreach($i in 1..6){if(-not (Good $k)){& $guard guard manual;Start-Sleep 1};$c=(GuardLines).Count;$pol.Rules.Remove($k);$v+=WaitGood $k 15000;Start-Sleep 2;$runs+=(GuardLines).Count-$c}
Say "$(Stats $v); guard runs per change: $($runs -join ',')"
Drop 'GT3'

Head 'B4. filter on our rule name only'
Register 'GT4' ($idx+" and *[EventData[Data[@Name='RuleName']='$k']]") 'Queue'; Start-Sleep 3
if(-not (Good $k)){& $guard guard manual;Start-Sleep 2}
$c=(GuardLines).Count; New-NetFirewallRule -DisplayName 'OtherX' -Direction Inbound -Action Block|Out-Null; Start-Sleep 3; Say "unrelated add -> $((GuardLines).Count-$c) guard runs"
$v=@();foreach($i in 1..4){$pol.Rules.Remove($k);$v+=WaitGood $k 15000;Start-Sleep 2}; Say "our rule: $(Stats $v)"
Drop 'GT4'

Head 'B5. one-minute timer alone'
if(-not (Good $k)){& $guard guard manual}
$c=(GuardLines).Count; Register 'GT5' $null 'Queue' -minute; Start-Sleep 20
$v=@();foreach($i in 1..3){$pol.Rules.Remove($k);$v+=WaitGood $k 90000;Start-Sleep 7}; Say "$(Stats $v)"; GuardLines|select -Skip $c|%{Say $_}
Drop 'GT5'

}
if($Part -eq 4){
Head 'C. does a real connection slip through'
Copy-Item -Recurse -Force "$dir\bin" "$dir\t2"; Copy-Item "$dir\bin\GuardProbe.exe" "$dir\t2\GuardProbe.exe" -Force
$app="$dir\t2\GuardProbe.exe"; $ip='1.1.1.1'
$pol.Rules.Remove($k); Remove-ItemProperty $reg $k; Say "no rule: $(& $app connect $ip 80 4000)"
$k2=Key 77; Set-ItemProperty $reg $k2 $app; & $guard guard manual; Start-Sleep 1
Say "rule in place: $(& $app connect $ip 80 4000)"
Register 'GT6' $idx 'Queue'; Start-Sleep 3
foreach($i in 1..3){
 Remove-Item "$dir\hold.log" -EA SilentlyContinue
 $p=Start-Process $app -ArgumentList "hold $ip 80 14 $dir\hold.log" -PassThru -WindowStyle Hidden; Start-Sleep 3
 Say "delete now"; $pol.Rules.Remove($k2); $w=WaitGood $k2 15000; Say "rule back after $w ms"; $p.WaitForExit(20000)|Out-Null
 Get-Content "$dir\hold.log"|select -First 6|%{Say "  app: $_"}; Say "  app last: $(Get-Content "$dir\hold.log"|select -Last 1)"
}
Drop 'GT6'

Head 'D. can a rule stop an app from reaching a local port'
$ls=[Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,18997);$ls.Start()
Say "with the restrict rule: $(& $app connect 127.0.0.1 18997 3000)"
$r=New-Object -ComObject HNetCfg.FWRule;$r.Name='LoopTest';$r.ApplicationName=$app;$r.Direction=2;$r.Protocol=6;$r.RemoteAddresses='127.0.0.1';$r.RemotePorts='18997';$r.Action=0;$r.Profiles=7;$r.Enabled=$true;$pol.Rules.Add($r);Start-Sleep 1
Say "plus a rule blocking 127.0.0.1:18997: $(& $app connect 127.0.0.1 18997 3000)"
$r=New-Object -ComObject HNetCfg.FWRule;$r.Name='LoopTest2';$r.ApplicationName=$app;$r.Direction=2;$r.Protocol=256;$r.RemoteAddresses='*';$r.Action=0;$r.Profiles=7;$r.Enabled=$true;$pol.Rules.Add($r);Start-Sleep 1
Say "plus a rule blocking everything: $(& $app connect 127.0.0.1 18997 3000)"
$ls.Stop()

Head 'E. firewall reset'
Register 'GT7' '*' 'Queue'; Start-Sleep 3; $b=LastId
netsh advfirewall reset | Out-Null; $w=WaitGood $k2 20000; Say "rule back after $w ms"; Start-Sleep 2
Say "events: $((NewEvents $b|group Id|%{"$($_.Name)x$($_.Count)"}) -join ', ')"
$c=(GuardLines).Count; Start-Sleep 10; Say "guard runs in the next 10 s: $((GuardLines).Count-$c)"
Drop 'GT7'
}
if(Test-Path "$dir\error.log"){Head 'errors';Get-Content "$dir\error.log"|select -First 20}
exit 0
