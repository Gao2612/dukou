# 自动构建里装、卸、看守测试共用的小工具。会改这台电脑的系统设置，只能在一次性的测试机上跑。
$ErrorActionPreference = 'Stop'
if (-not $env:GITHUB_ACTIONS) { throw '只在自动构建的测试机上跑' }
$script:Failed = 0
function Check([string]$What, $Ok, [string]$Detail = '') {
    if ($Ok) { Write-Host "  通过  $What" } else { Write-Host "  没过  $What  $Detail" -ForegroundColor Red; $script:Failed++ }
}
function Section([string]$Name) { Write-Host "`n== $Name" }
function Finish { if ($script:Failed) { throw "$script:Failed 项没过" }; Write-Host "`n全部通过" }
function Run([string]$File) { $p = Start-Process $File -ArgumentList $args -Wait -PassThru; $p.ExitCode }

$Folder = "$env:ProgramFiles\Dukou"
$Data = "$env:LOCALAPPDATA\Dukou"

# 一个没有管理员权限的账户，用来试「普通程序能不能动手脚」。权限和管理员平时没提权的状态一样：读得到，改不了。
$Password = -join ((48..57) + (65..90) + (97..122) | Get-Random -Count 24 | ForEach-Object { [char]$_ }) + '!a1'
$Secure = ConvertTo-SecureString $Password -AsPlainText -Force
New-LocalUser dukou-plain -Password $Secure -ErrorAction SilentlyContinue | Out-Null
Set-LocalUser dukou-plain -Password $Secure
Add-LocalGroupMember -SID S-1-5-32-545 -Member dukou-plain -ErrorAction SilentlyContinue
$Plain = [pscredential]::new("$env:COMPUTERNAME\dukou-plain", $Secure)

# 以那个账户跑一段 PowerShell，返回它输出的文字。
function AsPlain([scriptblock]$Script) {
    $id = [guid]::NewGuid().ToString('N'); $out = "$env:PUBLIC\$id.txt"
    $code = "try { `$r = & { $Script } 2>&1 | Out-String } catch { `$r = 'ERROR ' + `$_ }; Set-Content -LiteralPath '$out' -Value (""user="" + [Environment]::UserName + ""`n"" + `$r) -Encoding utf8"
    Start-Process powershell.exe -Credential $Plain -WorkingDirectory "$env:SystemDrive\" -Wait -WindowStyle Hidden -ArgumentList '-NoProfile', '-EncodedCommand', ([Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($code)))
    $text = Get-Content -LiteralPath $out -Raw -Encoding utf8
    if ($text -notmatch 'user=dukou-plain') { throw "没能以普通账户运行：$text" }
    $text
}

# 同一个用户，但去掉管理员身份：和平时没点管理员窗口的程序一样。
function AsMeUnelevated([scriptblock]$Script) {
    $id = [guid]::NewGuid().ToString('N'); $out = "$env:PUBLIC\$id.txt"; $file = "$env:PUBLIC\$id.ps1"
    Set-Content -LiteralPath $file -Encoding utf8 -Value "`$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole('Administrators'); try { `$r = & { $Script } 2>&1 | Out-String } catch { `$r = 'ERROR ' + `$_ }; Set-Content -LiteralPath '$out.tmp' -Value (""user="" + [Environment]::UserName + "" admin="" + `$admin + ""`n"" + `$r) -Encoding utf8; Move-Item -LiteralPath '$out.tmp' '$out'"
    runas.exe /trustlevel:0x20000 "powershell.exe -NoProfile -ExecutionPolicy Bypass -File $file" | Out-Null
    for ($i = 0; $i -lt 150 -and -not (Test-Path -LiteralPath $out); $i++) { Start-Sleep -Milliseconds 200 }
    $text = Get-Content -LiteralPath $out -Raw -Encoding utf8
    if ($text -notmatch 'admin=False') { throw "没能去掉管理员身份：$text" }
    $text
}
