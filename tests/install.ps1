# 在一次性的 Windows 测试机上，把安装、更新、卸载各走一遍。
param([Parameter(Mandatory)][string]$Setup, [Parameter(Mandatory)][string]$App)
. "$PSScriptRoot\lib.ps1"
$shell = New-Object -ComObject WScript.Shell
function Link($path, $target) { $s = $shell.CreateShortcut($path); $s.TargetPath = $target; $s.Save() }
function Target($path) { (New-Object -ComObject Shell.Application).NameSpace((Split-Path $path)).ParseName((Split-Path $path -Leaf)).GetLink.Path }

Section '准备：旧版手动装在用户文件夹里'
$old = "$env:LOCALAPPDATA\Programs\Dukou"
New-Item -ItemType Directory -Force $old, $Data | Out-Null
Copy-Item "$App\Dukou*" $old; Set-Content "$old\mine.txt" '用户自己的文件'
Set-Content "$Data\rules.json" '[]'
$desktop = "$([Environment]::GetFolderPath('Desktop'))\dk.lnk"; $startup = "$([Environment]::GetFolderPath('Startup'))\dk.lnk"; $other = "$([Environment]::GetFolderPath('Desktop'))\other.lnk"
Link $desktop "$old\Dukou.exe"; Link $startup "$old\Dukou.exe"; Link $other "$env:WINDIR\notepad.exe"

Section '安装，环境变量里放上捣乱的值'
$env:DOTNET_STARTUP_HOOKS = 'C:\nowhere\evil.dll'; $env:DOTNET_ROOT = 'C:\nowhere'
$code = Run $Setup --install --quiet
$env:DOTNET_STARTUP_HOOKS = $null; $env:DOTNET_ROOT = $null
Check '安装返回 0' ($code -eq 0) "$code $(Get-Content "$env:ProgramFiles\Dukou-安装出错.txt" -Raw -ErrorAction SilentlyContinue)"
if ($code) { Finish }
$same = Get-ChildItem $App -File | Where-Object { (Get-FileHash $_).Hash -ne (Get-FileHash "$Folder\$($_.Name)" -ErrorAction SilentlyContinue).Hash }
Check '装进去的文件和打包的一样' (-not $same) "$same"
Check '没有留下临时文件夹' (-not (Test-Path "$Folder.new") -and -not (Test-Path "$Folder.old"))
Check '开始菜单快捷方式' ((Target "$env:ProgramData\Microsoft\Windows\Start Menu\Programs\渡口.lnk") -eq "$Folder\Dukou.exe")
$entry = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Dukou'
Check '已安装的应用里有渡口' ((Get-ItemProperty $entry).DisplayName -eq '渡口')
Check '旧程序删了，用户自己的文件还在' (-not (Test-Path "$old\Dukou.exe") -and (Test-Path "$old\mine.txt"))
Check '桌面和启动项的快捷方式改到新位置' ((Target $desktop) -eq "$Folder\Dukou.exe" -and (Target $startup) -eq "$Folder\Dukou.exe")
Check '别的快捷方式没动' ((Target $other) -like '*notepad.exe')
Check '应用列表没动' ((Get-Content "$Data\rules.json" -Raw).Trim() -eq '[]')
Check '装好的渡口能跑自检' ((Run "$Folder\Dukou.exe" --test) -eq 0)

Section '普通权限改不了装好的程序'
$owners = Get-ChildItem $Folder -Recurse -Force | ForEach-Object { (Get-Acl $_.FullName).Owner } | Sort-Object -Unique
Check '所有者是管理员组，不是当前用户' ("$owners" -eq 'BUILTIN\Administrators' -and (Get-Acl $Folder).Owner -eq 'BUILTIN\Administrators') "$owners"
$r = AsMeUnelevated { Set-Content 'C:\Program Files\Dukou\Dukou.exe' x; Remove-Item 'C:\Program Files\Dukou\Dukou.dll'; icacls 'C:\Program Files\Dukou' /grant 'Everyone:F'; icacls 'C:\Program Files\Dukou\Dukou.dll' /grant 'Everyone:F'; New-Item 'C:\Program Files\Dukou\evil.dll' }
Check '同一个用户，没提权时也改不了' ((Test-Path "$Folder\Dukou.dll") -and -not (Test-Path "$Folder\evil.dll") -and (Get-Item "$Folder\Dukou.exe").Length -gt 1000 -and (icacls $Folder) -notmatch 'Everyone') $r
$r = AsPlain { Set-Content 'C:\Program Files\Dukou\Dukou.exe' x; if ($?) { 'WROTE' }; Remove-Item 'C:\Program Files\Dukou\Dukou.dll'; Rename-Item 'C:\Program Files\Dukou' D2; New-Item 'C:\Program Files\Dukou\evil.dll' }
Check '写、删、改名、加文件都被拒绝' ($r -notmatch 'WROTE' -and (Test-Path "$Folder\Dukou.dll") -and -not (Test-Path "$Folder\evil.dll") -and (Get-Item "$Folder\Dukou.exe").Length -gt 1000) $r

Section '更新：文件被占用时原样不动，放开后换上新的'
Set-Content "$Folder\stale.txt" old
$hold = [IO.File]::Open("$Folder\Dukou.dll", 'Open', 'Read', 'None')
$code = Run $Setup --install --quiet
$hold.Close()
Check '返回「正在使用」' ($code -eq 20) $code
Check '原来的还完整' ((Test-Path "$Folder\stale.txt") -and (Test-Path "$Folder\Dukou.exe") -and -not (Test-Path "$Folder.new"))
Check '更新成功' ((Run $Setup --install --quiet) -eq 0)
Check '旧文件不混在新的里' (-not (Test-Path "$Folder\stale.txt"))

Section '卸载，保留规则'
$probe = "$env:PUBLIC\probe.exe"; Copy-Item "$env:WINDIR\System32\curl.exe" $probe
Check '写一条规则' ((Run "$Folder\Dukou.exe" --rule $probe 1) -eq 0)
function Rules { @((New-Object -ComObject HNetCfg.FwPolicy2).Rules | Where-Object Name -like 'Dukou-*').Count }
$code = Run "$Folder\Dukou.Setup.exe" --uninstall --quiet
Check '卸载返回 0' ($code -eq 0) $code
Check '程序、快捷方式、登记都没了' (-not (Test-Path $Folder) -and -not (Test-Path $entry) -and -not (Test-Path "$env:ProgramData\Microsoft\Windows\Start Menu\Programs\渡口.lnk"))
Check '规则还在' ((Rules) -eq 1) (Rules)

Section '重装，再卸载并清空规则'
Check '重装' ((Run $Setup --install --quiet) -eq 0)
Check '卸载' ((Run "$Folder\Dukou.Setup.exe" --uninstall --quiet --clear-rules) -eq 0)
Check '规则清了，应用列表还在' ((Rules) -eq 0 -and (Test-Path "$Data\rules.json")) (Rules)
Check '卸载以后再卸载，说明没装' ((Run $Setup --uninstall --quiet) -eq 21)
Finish
