# 渡口 · 本机应用网络管理

Windows 桌面小工具：给指定应用加一层「出口约束」，让它只能经本机代理走指定地区，代理异常时自动请求应用正常退出。

- 语言/框架：C# / .NET 10（`net10.0-windows`，WPF + Windows 桌面运行时）
- 运行平台：Windows 10 22H2 / Windows 11 x64
- 当前版本：**0.4.0**

## 它做什么

| 模式 | 行为 |
| --- | --- |
| 跟随系统 | 不写规则，电脑平时怎么上网它就怎么上网 |
| 限制直连 | 在 Windows 防火墙写入一条出站规则，阻断除回环外的远程地址（DNS/UDP 一并堵），迫使它走本机代理 |
| 阻止出站 | 直接阻断该程序的新建对外连接 |

配套能力：

- **允许地区可切换**：候选地区列表（默认 `SG,JP,HK,TW,US,KR`）+ 当前生效的一个（`ActiveRegion`），两个独立来源（ipinfo / Cloudflare）返回的地区码都必须等于它才算通过；任一来源查不到也不算通过。周期检测时，Cloudflare 看到的出口 IP 没变就沿用 5 分钟内的 ipinfo 结果，打开 Claude 前总是重新查。
- **代理探测**：通过 Clash Verge / Mihomo 的命名管道读取内核版本，经 `127.0.0.1:7897` 检测出口地区。
- **启动前检查**（Claude Desktop 入口）：Mihomo 版本 / 出口地区 / 系统代理三项。
- **规则对账与状态回显**：详情面板显示规则是否真的写进防火墙、是否与模式相符、是否存在残留规则，并可一键清理。
- **暂停全部限制**：15 / 30 分钟，到点或手动恢复；**单条临时有效期**；**撤销上一步**；**变更预览**。
- **深色模式**跟随系统；活动日志可复制、可打开目录（只记时间、状态、错误类型，不记聊天内容或令牌）。

## 安装

双击 `渡口安装-版本号.exe`，确认一次管理员窗口。需要 .NET 10 Desktop Runtime（x64）。

- 程序装到 `C:\Program Files\Dukou`，普通程序改不了那里的文件。以前复制到 `%LOCALAPPDATA%\Programs\Dukou` 的旧版会删掉，指向它的快捷方式改到新位置。
- 更新也是双击新的安装文件。文件被占用或中途出错时，原来的版本原样留着。
- 卸载在 Windows「设置 → 应用 → 已安装的应用」里，会问要不要同时解除全部限制。应用列表和设置留着。
- 安装文件自己打包：在 Windows 上运行 `build-setup.ps1`，产物在 `out` 里。每个 PR 的自动构建也会打一份。

## 构建与运行

前置：.NET SDK（10.x 或以上，目标框架 `net10.0-windows`）、.NET 10 Desktop Runtime。

```bash
# 编译（Release），产物在 Dukou/bin/Release/net10.0-windows
dotnet build -c Release

# 单元测试，不会动本机防火墙
dotnet test Dukou.Tests

# 自检：渲染界面截图 preview.png、写 test.txt
Dukou.exe --test

# 输出当前配置/出口/内核版本/规则列表到 status.json
Dukou.exe --status
```

命令行参数：

| 参数 | 作用 |
| --- | --- |
| `--plan <计划文件> <SHA-256>` | 界面提权时用：核对内容后一次办完写入和删除 |
| `--rule <exe路径> <0\|1\|2>` | 写入/更新/删除这一个路径的规则，给脚本用 |
| `--pauseall` | 删除全部 `Dukou-*` 规则（暂停） |
| `--restoreall` | 按当前账号的 `rules.json` 重写全部规则（恢复）；找不到列表返回 14 |
| `--status` | 把状态写成 JSON |
| `--test` | 在本机走一遍只读检查，并把界面画成图片 |

> 写防火墙规则与暂停/恢复需要管理员权限，程序以 `runas` 拉起自身完成。

## 代码结构

| 位置 | 内容 |
| --- | --- |
| `Dukou.Core/` | 全部判断和规则读写，不依赖界面。`Guard.cs` 是状态和操作的入口，`Firewall.cs` 读写规则，`Plan.cs` 是交给提权进程的计划，`AppPaths.cs` 管路径和同一应用的多个版本 |
| `Dukou/` | WPF 界面、托盘、命令行入口（`Program.cs`）和系统接口（`WindowsHost.cs`） |
| `Dukou.Tests/` | 单元测试；真实防火墙的几项只在自动构建里跑 |

## 数据与配置

都在 `%LOCALAPPDATA%\Dukou\`：

| 文件 | 说明 |
| --- | --- |
| `rules.json` | 用户添加的应用条目：路径、模式、是否异常退出、有效期 |
| `settings.json` | 可选配置：候选地区、当前地区、代理地址、轮询间隔、日志上限；另记录暂停到几点（`PauseUntil`）；不存在即全用默认 |
| `activity.log` | 活动日志（自动轮转，256 KB 转 `.old`） |
| `status.json` / `test.txt` / `preview.png` | 诊断与自检产物 |

`settings.json` 示例：

```json
{
  "ExpectedRegions": ["SG", "JP", "HK", "TW", "US", "KR"],
  "ActiveRegion": "SG",
  "ProxyHost": "127.0.0.1",
  "ProxyPort": 7897,
  "IntervalSeconds": 30,
  "LogMaxBytes": 256000
}
```

## 安全边界

- 规则名 `Dukou-<全路径 SHA256 前 24 位>`，按应用路径唯一；改模式只更新同一条规则，点「应用规则」会把被停用或改动过的规则一并改回来。
- 拒绝系统目录、UNC 路径、代理内核与 shell 类程序；`.lnk` 解析后拒绝浏览器/通用启动器。
- 规则写在系统防火墙里，程序退出后依然生效（fail-closed）。
- Windows 防火墙不拦本机回环地址，所以「阻止出站」的应用仍可能经本机代理联网。
- 渡口装在 `%LOCALAPPDATA%` 时，同一账号下的其他程序也能改它的文件，再借管理员确认提权。介意的话，把它放到 `Program Files` 下再用。
- 措辞保守：「限制直连」只做启动前与周期检查，不保证应用实际走哪条线路。

## 文档

- [`渡口-迭代方案.md`](渡口-迭代方案.md) — 迭代路线（0.3 加固 / 0.4 可控 / 0.5 守护 / 0.6+）
- [`渡口-0.5守护方案.md`](渡口-0.5守护方案.md) — 0.5 服务化与守护设计（仅方案，未实现）
- [`CHANGELOG.md`](CHANGELOG.md) — 版本变更记录

## 许可

尚未选定；如需开源请补充 LICENSE。
