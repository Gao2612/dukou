# 在真的窗口上点一遍：加限制、核对防火墙、撤销、暂停、恢复、移除、换页。只给自动构建用。
# 会读写当前账号的渡口数据和本机防火墙规则，所以平时不要在自己电脑上跑；要跑先设 DUKOU_UI_TEST=1。
param([string]$Exe, [string]$Shots)
if ($env:DUKOU_UI_TEST -ne '1') { throw '这个脚本会改动渡口的数据和防火墙规则，确认要跑请先设 DUKOU_UI_TEST=1' }
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms, System.Drawing
$A = [System.Windows.Automation.AutomationElement]; $T = [System.Windows.Automation.TreeScope]
$data = "$env:LOCALAPPDATA\Dukou"; New-Item -ItemType Directory -Force $data, $Shots | Out-Null
$app = "$env:TEMP\dukou-ui\probe.exe"; New-Item -ItemType Directory -Force (Split-Path $app) | Out-Null
Copy-Item "$env:SystemRoot\System32\curl.exe" $app -Force
ConvertTo-Json -InputObject @(@{ File = $app; Mode = 0 }) | Set-Content "$data\rules.json" -Encoding utf8

function Until($what, [scriptblock]$test, $seconds = 20) {
  $end = (Get-Date).AddSeconds($seconds)
  while ((Get-Date) -lt $end) { $r = & $test; if ($r) { return $r }; Start-Sleep -Milliseconds 200 }
  Shot 'failed'; Get-Content "$data\activity.log" -ErrorAction SilentlyContinue; throw "等不到：$what"
}
function Shot($name) {
  try { $b = [System.Windows.Forms.SystemInformation]::VirtualScreen; $i = New-Object Drawing.Bitmap $b.Width, $b.Height; $g = [Drawing.Graphics]::FromImage($i); $g.CopyFromScreen(0, 0, 0, 0, $i.Size); $i.Save("$Shots\live-$name.png") } catch { "截图没成功：$_" }
}
function Find($name) {
  $all = $script:window.FindAll($T::Descendants, (New-Object System.Windows.Automation.PropertyCondition $A::NameProperty, $name))
  foreach ($e in $all) { if (-not $e.Current.IsOffscreen -and $e.Current.IsEnabled -and $e.Current.ControlType.ProgrammaticName -ne 'ControlType.Text') { return $e } }
}
function Press($name) {
  $e = Until "「$name」" { Find $name }
  foreach ($p in $e.GetSupportedPatterns()) {
    if ($p.ProgrammaticName -like 'InvokePattern*') { $e.GetCurrentPattern($p).Invoke(); return }
    if ($p.ProgrammaticName -like 'SelectionItemPattern*') { $e.GetCurrentPattern($p).Select(); return }
    if ($p.ProgrammaticName -like 'TogglePattern*') { $e.GetCurrentPattern($p).Toggle(); return }
  }
  throw "「$name」点不了"
}
function Rules { @(Get-NetFirewallRule -Name '*' -ErrorAction SilentlyContinue | Where-Object DisplayName -like 'Dukou-*') }
function Step($text) { "通过  $text" }

$p = Start-Process $Exe -PassThru
$script:window = Until '主窗口' { $A::RootElement.FindFirst($T::Children, (New-Object System.Windows.Automation.PropertyCondition $A::ProcessIdProperty, $p.Id)) }
Until '第一次检测结束' { Find '重新检测' } | Out-Null; Step '打开'
Press '限制直连'; Press '应用更改'; Press '继续'
Until '写入规则' { (Rules).Count -eq 1 } | Out-Null; Shot 'limited'; Step '限制直连：防火墙里有了规则'
Press '撤销上一步'; Press '撤销'
Until '规则删除' { (Rules).Count -eq 0 } | Out-Null; Step '撤销：规则没了'
Press '阻止出站'; Press '应用更改'; Press '继续'
Until '写入规则' { (Rules).Count -eq 1 } | Out-Null; Step '阻止出站'
Press '暂停全部限制 15 分钟'; Press '暂停'
Until '暂停后没有规则' { (Rules).Count -eq 0 } | Out-Null; Shot 'paused'; Step '暂停'
Press '恢复限制'
Until '恢复后有规则' { (Rules).Count -eq 1 } | Out-Null; Step '恢复'
Press '移除'; Until '移除确认框' { Find '取消' } | Out-Null
$yes = @($window.FindAll($T::Descendants, (New-Object System.Windows.Automation.PropertyCondition $A::NameProperty, '移除')) | Where-Object { $_.Current.AutomationId -eq 'SheetAccept' })[0]
$yes.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
Until '移除后没有规则' { (Rules).Count -eq 0 -and (Get-Content "$data\rules.json" -Raw).Trim() -eq '[]' } | Out-Null; Step '移除'
foreach ($page in '专用线路', 'Claude', '活动', '应用') { Press $page; Start-Sleep -Milliseconds 300; Shot $page }; Step '换页'
Press '退出'
if (-not $p.WaitForExit(10000)) { Shot 'exit'; throw '没有正常退出' }
if ($p.ExitCode -ne 0) { throw "退出码 $($p.ExitCode)" }; Step '退出'
$log = Get-Content "$data\activity.log"; if ($log -match '出错') { $log; throw '活动记录里有出错' }
