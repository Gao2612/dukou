# 在一次性的 Windows 测试机上，装好渡口后开着界面，试界面和后台看守怎么配合：看守的状态、补规则、到点恢复只由看守做、看守停了由渡口接手。
param([Parameter(Mandatory)][string]$Setup, [Parameter(Mandatory)][string]$Shots)
. "$PSScriptRoot\lib.ps1"
New-Item -ItemType Directory -Force $Data, $Shots | Out-Null
. "$PSScriptRoot\..\scripts\ui-lib.ps1"
$fw = New-Object -ComObject HNetCfg.FwPolicy2; $key = 'HKLM:\SOFTWARE\Dukou'
function Rules { @($fw.Rules | Where-Object { $_.Name -like 'Dukou-*' }).Count }
function Edit($name, [scriptblock]$change) { $v = (Get-ItemProperty $key).$name | ConvertFrom-Json; & $change $v; Set-ItemProperty $key $name ($v | ConvertTo-Json -Depth 5 -Compress) }
function Log { Get-Content "$Data\activity.log" -Encoding utf8 -ErrorAction SilentlyContinue }
$app = "$env:PUBLIC\apps\probe.exe"; New-Item -ItemType Directory -Force (Split-Path $app) | Out-Null; Copy-Item "$env:WINDIR\System32\curl.exe" $app
ConvertTo-Json -InputObject @(@{ File = $app; Mode = 1 }) | Set-Content "$Data\rules.json" -Encoding utf8
'{"IntervalSeconds":5}' | Set-Content "$Data\settings.json" -Encoding utf8
Check '安装返回 0' ((Run $Setup --install --quiet) -eq 0) (Get-Content "$env:ProgramFiles\Dukou-安装出错.txt" -Raw -ErrorAction SilentlyContinue)
Until '看守写好规则' { (Rules) -eq 1 } 60 | Out-Null

Section '看守在跑'
$p = Open "$Folder\Dukou.exe"
Until '后台看守正常' { Find '后台看守正常' } 90 | Out-Null; Check '侧栏显示后台看守正常' $true
$fw.Rules.Remove(@($fw.Rules | Where-Object { $_.Name -like 'Dukou-*' })[0].Name)
Until '补回并写进活动' { (Rules) -eq 1 -and (Log) -match '看守已补回' } 60 | Out-Null; Check '删掉规则：看守补回，活动里记了一笔' $true
Press '后台看守正常'; Until '详情' { Find '知道了' } | Out-Null; Start-Sleep -Milliseconds 500; Shot 'watch'; Press '知道了'; Check '点开能看到它做过的事' $true

Section '暂停到点只由看守恢复'
Press '暂停全部限制 15 分钟'; Press '暂停'
Until '规则删除' { (Rules) -eq 0 } | Out-Null
Until '名单记下暂停' { ((Get-ItemProperty $key).List | ConvertFrom-Json).PauseUntil -gt 0 } | Out-Null; Check '在界面上暂停，名单也记下了' $true
# 不真等 15 分钟：把看守那边的到点时间提前，界面这边不动，看它会不会跟上。
Edit 'List' { param($v) $v.PauseUntil = [DateTime]::UtcNow.Ticks }
Until '看守恢复、界面跟上' { (Rules) -eq 1 -and (Find '暂停全部限制 15 分钟') } 100 | Out-Null
$log = Log
Check '只有看守恢复了一次，渡口没有再做' (@($log -match '看守已恢复全部限制').Count -eq 1 -and -not ($log -match '已自动恢复限制|已恢复全部限制$' -notmatch '看守')) ($log -join "`n")

Section '看守停了，渡口接手'
Get-ScheduledTask -TaskPath '\Dukou\' | Disable-ScheduledTask | Out-Null; Start-Sleep 2
Press '暂停全部限制 15 分钟'; Press '暂停'
Until '规则删除' { (Rules) -eq 0 } | Out-Null
Edit 'Status' { param($v) $v.LastRun = [DateTime]::UtcNow.AddMinutes(-9).Ticks }
Until '后台看守停了' { Find '后台看守停了' } 180 | Out-Null; Shot 'watch-stopped'; Check '两分钟后界面提醒看守停了' $true
Press '恢复限制'; Until '规则回来' { (Rules) -eq 1 } | Out-Null; Check '在渡口里照样能恢复' $true
Get-ScheduledTask -TaskPath '\Dukou\' | Enable-ScheduledTask | Out-Null
Until '后台看守正常' { Find '后台看守正常' } 100 | Out-Null; Check '看守重新跑起来后，提醒消失' $true

Press '退出'; Start-Sleep 1; if (Find '取消') { (Until '确认退出' { @($window.FindAll($T::Descendants, (New-Object System.Windows.Automation.PropertyCondition $A::AutomationIdProperty, 'SheetAccept')))[0] }).GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }
Check '正常退出' ($p.WaitForExit(10000) -and $p.ExitCode -eq 0)
Check '没有出错的记录' (-not ((Log) -match '出错'))
Finish
