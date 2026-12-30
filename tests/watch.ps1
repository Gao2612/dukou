# 在一次性的 Windows 测试机上，装好渡口后试后台看守：补规则、到点恢复、到期解除、普通程序动不了手脚。全程不打开渡口的界面。
param([Parameter(Mandatory)][string]$Setup)
. "$PSScriptRoot\lib.ps1"
$fw = New-Object -ComObject HNetCfg.FwPolicy2
$key = 'HKLM:\SOFTWARE\Dukou'
function List { (Get-ItemProperty $key).List | ConvertFrom-Json }
function Status { $s = (Get-ItemProperty $key -ErrorAction SilentlyContinue).Status; if ($s) { $s | ConvertFrom-Json } }
function Ours($file) { , @($fw.Rules | Where-Object { $_.Name -like 'Dukou-*' -and (-not $file -or $_.ApplicationName -eq $file) }) }
function Good($file) { $r = Ours $file; $r.Count -eq 1 -and $r[0].Enabled -and $r[0].Action -eq 0 -and $r[0].RemoteAddresses -like '*126.255.255.255*' }
# 等到条件成立，返回毫秒；超时返回 -1。
function Until([scriptblock]$Ok, [int]$Seconds) { $w = [Diagnostics.Stopwatch]::StartNew(); while ($w.Elapsed.TotalSeconds -lt $Seconds) { if (& $Ok) { return $w.ElapsedMilliseconds }; Start-Sleep -Milliseconds 20 }; -1 }
function Plan($Plan) {
    $file = "$env:PUBLIC\plan.json"; [IO.File]::WriteAllText($file, ($Plan | ConvertTo-Json -Depth 5))
    Run "$Folder\Dukou.exe" --plan $file (Get-FileHash $file -Algorithm SHA256).Hash
}
function Online($file) { (Run $file -sS --noproxy '*' --connect-timeout 5 -o NUL https://www.cloudflare.com/cdn-cgi/trace) -eq 0 }
$os = Get-CimInstance Win32_OperatingSystem; Write-Host "$($os.Caption) $($os.Version)"

Section '安装：按原来的应用列表接手'
$dir = "$env:PUBLIC\apps"; New-Item -ItemType Directory -Force $dir, $Data | Out-Null
$apps = 0..9 | ForEach-Object { $f = "$dir\app$_.exe"; Copy-Item "$env:WINDIR\System32\curl.exe" $f; $f }
$a = $apps[0]
ConvertTo-Json @(@{ File = $a; Mode = 1 }) | Set-Content "$Data\rules.json"
Check '装之前能连外网' (Online $a)
$code = Run $Setup --install --quiet
Check '安装返回 0' ($code -eq 0) "$code $(Get-Content "$env:ProgramFiles\Dukou-安装出错.txt" -Raw -ErrorAction SilentlyContinue)"
if ($code) { Finish }
$ms = Until { Good $a } 15
Check "名单里的应用自动补上了规则（$ms 毫秒）" ($ms -ge 0)
if ($ms -lt 0) { Write-Host (Get-ItemProperty $key).List; Write-Host (Get-ItemProperty $key).Status; Finish }
Check '连不上外网了' (-not (Online $a))
Check '看守的记录能读到，没有问题' ((Until { $s = Status; $s -and $s.LastRun -gt 0 } 10) -ge 0 -and (Status).Problem -eq 0) (Status | ConvertTo-Json -Compress)

Section '规则被删或被改'
$ways = [ordered]@{
    '删除，防火墙接口' = { $fw.Rules.Remove((Ours $a)[0].Name) }
    '删除，netsh'      = { netsh advfirewall firewall delete rule name=$((Ours $a)[0].Name) | Out-Null }
    '删除，PowerShell' = { Remove-NetFirewallRule -DisplayName (Ours $a)[0].Name }
    '停用'             = { (Ours $a)[0].Enabled = $false }
    '改成允许'         = { (Ours $a)[0].Action = 1 }
    '改地址'           = { (Ours $a)[0].RemoteAddresses = '10.0.0.1' }
    '整个防火墙重置'   = { netsh advfirewall reset | Out-Null }
}
foreach ($name in $ways.Keys) {
    $times = foreach ($i in 1..3) { & $ways[$name]; Until { Good $a } 20; Start-Sleep -Milliseconds 2500 }
    Check "$name：$($times -join '、') 毫秒补回" (@($times | Where-Object { $_ -lt 0 -or $_ -gt 5000 }).Count -eq 0)
}
$before = (Status).Events.Count; Start-Sleep 10
Check '补完就安静，不会一直叫醒自己' ((Status).Events.Count -eq $before)
Check '没有任务卡着没退' (-not (Get-Process Dukou.Keeper -ErrorAction SilentlyContinue))

Section '十条一起删'
Check '加到十条' ((Plan @{ Set = @($apps | ForEach-Object { @{ File = $_; Mode = 1 } }) }) -eq 0 -and (Ours).Count -eq 10) (Ours).Count
foreach ($r in Ours) { $fw.Rules.Remove($r.Name); Start-Sleep -Milliseconds 80 }
$ms = Until { @($apps | Where-Object { -not (Good $_) }).Count -eq 0 } 20
Start-Sleep 3
Check "全部补回（$ms 毫秒），没有重复的" ($ms -ge 0 -and (Ours).Count -eq 10) (Ours).Count

Section '用户自己解除的，不会被补回来'
$name = (Ours $apps[9])[0].Name
Check '解除一条' ((Plan @{ Remove = @($name) }) -eq 0)
Start-Sleep 4
Check '没有补回来' ((Ours $apps[9]).Count -eq 0 -and (Ours).Count -eq 9)

Section '普通程序动不了手脚'
$list = (Get-ItemProperty $key).List
$tasks = Get-ScheduledTask -TaskPath '\Dukou\'
Check '两个任务都在，用系统账户' ($tasks.Count -eq 2 -and -not ($tasks | Where-Object { $_.Principal.UserId -notin 'SYSTEM', 'S-1-5-18' }))
$attack = {
    'TRY 改名单'; Set-ItemProperty 'HKLM:\SOFTWARE\Dukou' List '{}'; Remove-Item 'HKLM:\SOFTWARE\Dukou' -Recurse -Force; New-Item 'HKLM:\SOFTWARE\Dukou\x'
    'TRY 换程序'; Set-Content 'C:\Program Files\Dukou\Dukou.Keeper.exe' x; Set-Content 'C:\Program Files\Dukou\Dukou.Core.dll' x; Remove-Item 'C:\Program Files\Dukou\Dukou.Keeper.dll' -Force; New-Item 'C:\Program Files\Dukou\version.dll'
    'TRY 占住锁'; try { $f = [IO.File]::Open('C:\Program Files\Dukou\watch.lock', 'Open', 'Read', 'None'); 'LOCKED'; $f.Close() } catch { "$_" }
    'TRY 改任务和删任务'
    $s = New-Object -ComObject Schedule.Service; $s.Connect()
    try { $d = $s.GetFolder('\Dukou') } catch { "folder $_"; return }
    foreach ($t in @($d.GetTasks(1))) {
        try { $t.Enabled = $false; "DISABLED" } catch { "$_" }
        try { $t.SetSecurityDescriptor('D:(A;;FA;;;WD)', 0); "OPENED" } catch { "$_" }
        try { $t.Run($null) | Out-Null; "RAN" } catch { "$_" }
        try { $x = $t.Xml -replace 'Dukou\.Keeper\.exe', 'evil.exe'; $d.RegisterTask($t.Name, $x, 4, $null, $null, 5) | Out-Null; "REPLACED" } catch { "$_" }
        try { $d.DeleteTask($t.Name, 0); "DELETED" } catch { "$_" }
    }
}
function Untouched {
    $now = Get-ScheduledTask -TaskPath '\Dukou\' -ErrorAction SilentlyContinue
    (Get-ItemProperty $key).List -eq $list -and (Test-Path "$Folder\Dukou.Keeper.dll") -and (Get-Item "$Folder\Dukou.Keeper.exe").Length -gt 1000 -and (Get-Item "$Folder\Dukou.Core.dll").Length -gt 1000 -and -not (Test-Path "$Folder\version.dll") `
        -and @($now | Where-Object State -ne 'Disabled').Count -eq 2 -and -not ($now | Where-Object { $_.Actions[0].Execute -ne "$Folder\Dukou.Keeper.exe" })
}
$bad = 'DISABLED|OPENED|RAN|REPLACED|DELETED|LOCKED'
$r = AsPlain $attack
Check '另一个普通账户：改名单、换程序、占锁、改任务、删任务全部被拒' ((Untouched) -and $r -cnotmatch $bad) $r
$r = AsMeUnelevated $attack
Check '同一个用户没提权时：同样全部被拒' ((Untouched) -and $r -cnotmatch $bad) $r
$fw.Rules.Remove((Ours $a)[0].Name)
Check '试过以后看守照常工作' ((Until { Good $a } 20) -ge 0)

Section '暂停到点恢复，临时规则到期解除'
$end = (Get-Date).AddSeconds(45)
Check '设一条临时规则' ((Plan @{ Set = @(@{ File = $apps[8]; Mode = 1; ExpiresAt = $end.Ticks }) }) -eq 0)
Check '暂停' ((Plan @{ Clear = $true; PauseUntil = $end.Ticks }) -eq 0 -and (Ours).Count -eq 0)
Check '暂停中不补规则' ((Until { (Ours).Count -gt 0 } 20) -lt 0)
$ms = Until { (Ours).Count -ge 8 } 100; $late = ((Get-Date) - $end).TotalSeconds
Check ("到点后 {0:0} 秒恢复" -f $late) ($ms -ge 0 -and $late -gt 0 -and $late -lt 65) (Ours).Count
Start-Sleep 2
Check '到期的那条没有恢复，也不在名单里了' ((Ours $apps[8]).Count -eq 0 -and -not ((List).Rules.File -contains $apps[8]))

Section '更新安装'
$list = (Get-ItemProperty $key).List
Check '更新返回 0' ((Run $Setup --install --quiet) -eq 0) (Get-Content "$env:ProgramFiles\Dukou-安装出错.txt" -Raw -ErrorAction SilentlyContinue)
Check '名单没变，任务还在' ((Get-ItemProperty $key).List -eq $list -and (Get-ScheduledTask -TaskPath '\Dukou\').Count -eq 2)
$fw.Rules.Remove((Ours $a)[0].Name)
Check '更新后照样补' ((Until { Good $a } 20) -ge 0)

Section '卸载'
Check '卸载返回 0' ((Run "$Folder\Dukou.Setup.exe" --uninstall --quiet) -eq 0)
Check '任务、名单、程序都没了，规则留着' (-not (Get-ScheduledTask -TaskPath '\Dukou\' -ErrorAction SilentlyContinue) -and -not (Test-Path $key) -and -not (Test-Path $Folder) -and (Ours).Count -eq 8) (Ours).Count
$fw.Rules.Remove((Ours $a)[0].Name); Start-Sleep 4
Check '卸载后删规则，不会再被补回来' ((Ours $a).Count -eq 0)
Finish
