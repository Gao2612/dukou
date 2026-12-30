# 打出单个安装文件：out\渡口安装-版本号.exe。在 Windows 上用，需要 .NET 10 SDK。
# 对方电脑上要有 .NET 10 Desktop Runtime（x64）。
param([string]$Out = "$PSScriptRoot\out")
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$app = "$Out\app"; $zip = "$Out\payload.zip"
if (Test-Path $Out) { Remove-Item -LiteralPath $Out -Recurse -Force }
$common = '-c', 'Release', '-r', 'win-x64', '--self-contained', 'false', '-p:DebugType=none', '-nologo', '-v', 'quiet'
function Publish { dotnet publish @args; if ($LASTEXITCODE) { throw "dotnet publish 失败（$LASTEXITCODE）" } }
Publish "$PSScriptRoot\Dukou" @common -o $app
Publish "$PSScriptRoot\Dukou.Keeper" @common -o $app
# 随渡口装进去的那份不带安装内容，只管卸载。
Publish "$PSScriptRoot\Dukou.Setup" @common "-p:PublishSingleFile=true" -o $app
[IO.Compression.ZipFile]::CreateFromDirectory($app, $zip)
Publish "$PSScriptRoot\Dukou.Setup" @common "-p:PublishSingleFile=true" "-p:Payload=$zip" -o "$Out\setup"
$version = (Get-Item "$app\Dukou.exe").VersionInfo.ProductVersion.Split('+')[0]
Copy-Item "$Out\setup\Dukou.Setup.exe" "$Out\渡口安装-$version.exe"
Get-ChildItem $app, "$Out\*.exe" | Select-Object Name, Length
