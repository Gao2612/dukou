# 渡口 · 变更记录

## 0.4.0 — 2026-12-30

主题：可控——允许地区可切换、暂停、临时有效期、撤销、状态回显。

### 新增

- **「允许地区」切换**（顶栏下拉框）：
  - `settings.json` 新增 `ActiveRegion`，取值必须属于 `ExpectedRegions` 列表；列表是候选，当前只按选中的那一个判断。
  - `Core.RegionOk()` 改为：两个来源返回的地区码全部等于 `ActiveRegion` 才算通过（此前是"命中候选里任意一个"）。`ActiveRegion` 默认 `SG`，候选默认 `SG,JP,HK,TW,US,KR`（6 个）。
  - 切换后立即落盘 `settings.json`、记入日志并重新检测；自检 `--test` 与界面文案同步显示当前允许地区。
- **暂停全部限制**：底部「暂停 15 分钟 / 暂停 30 分钟 / 恢复限制」。暂停 = 提权删除全部 `Dukou-*` 规则，到点或点恢复 = 提权按 `rules.json` 重写；`settings.json` 记 `PauseUntil`，界面显示暂停到几点。
- **单条临时有效期**：右栏「有效期」下拉——永久 / 30 分钟 / 60 分钟 / 本次开机内有效。`Item.ExpiresAt`：正数=到期时间戳，负数=本次开机有效（重启后恢复）；到期自动删规则并回到「跟随系统」。
- **撤销上一步**：记录最近一次应用前的模式/异常退出/有效期，一键按同一提权流程恢复（只保留最近一次）。
- **变更预览**：点「应用规则」先弹结构化确认——程序路径、旧模式→新模式、将新建/更新/删除规则、有效期、是否含异常退出、需要管理员权限。
- **规则对账与回显**：详情显示「规则状态」（已生效 / 防火墙里找不到 / 与模式不符 / 程序已不存在 / 发现残留），并显示上次检测时间、允许地区、连续异常次数；列表顶部出现残留规则提示条和「清理」按钮。
- **深色模式**：跟随系统 `AppsUseLightTheme`，切换时界面颜色与列表状态色就地更新。
- **活动日志增强**：弹窗内可「复制全部」「打开日志目录」。
- 命令行新增 `--pauseall`、`--restoreall`；`--rule` 模式参数改为 `TryParse`，非法参数记日志并返回 11。

### 修复

- 「移除」按钮任意模式都可点；非「跟随系统」移除时先提权删规则，确认框写明。
- 「连续两次异常时请它正常退出」只在「限制直连」模式可勾选，其他模式自动取消。

### 测试记录

- `dotnet build -c Release`：0 警告 0 错误（0.4.0）
- `Dukou.exe --test`：退出码 0；`preview.png` 正常渲染新控件（允许地区下拉显示"韩国"、有效期下拉、暂停按钮）
- 切换验证：`{"ActiveRegion":"KR"}` → `test.txt` 的 `active KR`，界面与判定随之切换；本机实测出口在 `JP`/`KR` 间抖动（Clash 节点变动），`--status` 输出 `"region": "JP"`、`"ActiveRegion": "SG"`
- 覆盖安装：`%LOCALAPPDATA%\Programs\Dukou` 文件 MD5 与 Release 产物一致（Dukou.exe `88824984…`、Dukou.dll `22251a02…`、Dukou.pdb `dafab298…`）
- 原目录 `OneDrive\文档\ChatGPT\自搭建\Dukou` 源码已同步为 0.4.0 并重新编译通过
- 未做项（0.4 规划里保留）：托盘右键按应用快捷菜单、日志关键字筛选/着色、PerMonitorV2 清单与 125%/150% 实测、键盘可达性与 AutomationName

### 回退

- 0.2.0 备份（`release-0.2.0` 与 `backup-010-214040`）仍在；要回到 0.2.0 把 `release-0.2.0\*` 覆盖回安装目录即可。0.3.0 未单独留备份（被 0.4.0 直接覆盖）。
- `rules.json` 新增 `ExpiresAt` 字段（旧文件无此字段时按 0 读，等于永久）；`settings.json` 新增 `ActiveRegion`、`PauseUntil`，删除即回默认（`ActiveRegion` 回落为 `ExpectedRegions` 第一项）。
- 暂停到点未恢复时：再次打开渡口会触发恢复（`Check()` 比对 `PauseUntil`）。

## 0.3.0 — 2026-12-30

主题：可配置地区、启动对账、健壮性修复。

### 新增

- `%LOCALAPPDATA%\Dukou\settings.json`（可选配置，不存在即全用默认）：

  ```json
  {
    "ExpectedRegions": ["SG", "JP"],
    "ProxyHost": "127.0.0.1",
    "ProxyPort": 7897,
    "IntervalSeconds": 30,
    "LogMaxBytes": 256000
  }
  ```

  - `ExpectedRegions` 是候选地区列表（0.3.0 曾实现为"命中任意一个即通过"，**0.4.0 已按需求改为只按 `ActiveRegion` 单值判断**）。
  - 启动前检查（Claude 入口）、健康检测、托盘气泡、界面文案全部改为读配置，不再硬编码 `SG` 与 `7897`。
  - 配置值非法时回退默认：地区必须两位大写字母；端口 1–65535；间隔 5–3600 秒；日志上限 ≥1024 字节。

- 启动/刷新时**对账**：读取全部 `Dukou-*` 防火墙规则，与界面条目比对。
  - 详情面板新增「规则状态」一行：已生效 / 防火墙里找不到 / 与模式不符（点重新应用即修复）/ 程序已不存在 / 残留规则。
  - 列表顶部在存在无主规则时出现黄色提示条 + 「清理」按钮。

- `Dukou.exe --status`：把当前配置、代理出口、内核版本、渡口规则列表以 JSON 写入 `%LOCALAPPDATA%\Dukou\status.json`，供脚本或人工排查。

### 修复

- `Core.Version()` 改为遍历所有 `verge-mihomo-*` / `mihomo-*` 管道逐个尝试，不再用 `.Single()`；同时有多内核实例时不会误判「控制接口不可用」。
- 系统代理匹配改为归一化：支持 `http://127.0.0.1:7897`、`host:port;host:port` 等形式，也认 `[::1]` 与 `localhost`。
- 系统代理端口、出口检测所用代理地址统一取自配置，改端口只需改配置。
- `--rule` 的第三个参数改用 `int.TryParse`，非法参数返回固定错误码 11；`Region()` 的 Cloudflare 解析改用 `FirstOrDefault`，不再靠异常兜底。
- 「移除」按钮现在任意模式都可点；非「跟随系统」的条目移除时会先提权删除防火墙规则，确认框说明这一点。

### 测试记录

- `dotnet build -c Release`：0 警告 0 错误
- `Dukou.exe --test`：退出码 0；`test.txt` 输出 `15 links / SG / Mihomo v1.19.35 / dry 0 / regions SG / port 7897 / dukou-rules 0`
- 多地区实测：`{"ExpectedRegions":["sg","jp"],"IntervalSeconds":20}` → 读取为 `SG,JP` 且出口 SG 判定通过；`{"ExpectedRegions":["JP","US"]}` 时自检返回 9（按预期失败）
- 自定义端口实测：`{"ProxyPort":7898}` → 出口检测变为「无法确认」，说明端口已生效
- 界面截图（`preview.png`）确认新增的规则状态行正常显示

### 回退

- 旧版备份仍在 `%LOCALAPPDATA%\Dukou\release-0.2.0` 与 `backup-010-214040`，覆盖回 `%LOCALAPPDATA%\Programs\Dukou` 即可。
- 删除 `settings.json` 即恢复全部默认配置；`rules.json` 结构与 0.2.0 完全兼容，无新增持久化字段。
