# 在真的窗口上找按钮、点按钮、截图的小工具。用之前先设好 $data（渡口的数据目录）和 $Shots（截图放哪）。
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms, System.Drawing
$A = [System.Windows.Automation.AutomationElement]; $T = [System.Windows.Automation.TreeScope]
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
function Open($exe) {
  $p = Start-Process $exe -PassThru
  $script:window = Until '主窗口' { $A::RootElement.FindFirst($T::Children, (New-Object System.Windows.Automation.PropertyCondition $A::ProcessIdProperty, $p.Id)) }
  Until '第一次检测结束' { Find '重新检测' } | Out-Null
  $p
}
