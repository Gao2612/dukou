using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace Dukou;

/// <summary>
/// Dukou.exe --test：在这台电脑上走一遍只读的检查，把界面画成 preview.png，结果写进 test.txt。
/// 判断逻辑由 Dukou.Tests 覆盖，这里只看必须在 Windows 上才知道的事。
/// </summary>
static class SelfTest
{
    public static int Run(string[] args)
    {
        var files = DataFiles.Default;
        Directory.CreateDirectory(files.Root);
        var host = new WindowsHost();
        var guard = Demo.Make(files);
        guard.Reload().GetAwaiter().GetResult();
        var window = new Shell(guard);
        // 每页的浅色、深色，以及两种常见缩放，各画一张，方便对照。
        window.Width = 1120; window.Height = 740; foreach (var page in new[] { "apps", "entry", "claude", "log" })
        {
            window.Open(page); if (page == "entry") Demo.Line(window, guard, true);
            foreach (bool dark in new[] { false, true }) { window.UseTheme(dark); window.FillList(guard.Items.FirstOrDefault()); Render(window, Path.Combine(files.Root, "preview-" + page + (dark ? "-dark" : "") + ".png")); }
        }
        window.UseTheme(true); window.Open("entry"); Demo.Line(window, guard, false); Render(window, Path.Combine(files.Root, "preview-entry-none-dark.png"));
        window.UseTheme(false); window.Open("apps");
        _ = window.GetType().GetMethod("Ask", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Invoke(window, ["更改「Claude」的网络规则？", "规则：跟随系统 → 限制直连\n有效期：永久生效\n位置：3 个版本位置一起改\n\n接下来 Windows 会请你确认管理员权限。", "继续", false]);
        window.Say("已生效。重新打开这个应用，已连上的旧连接才会断开"); Render(window, Path.Combine(files.Root, "preview-sheet.png"));
        window.GetType().GetMethod("CloseSheet", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Invoke(window, [false]);
        ((FrameworkElement)window.FindName("Toast")).Visibility = Visibility.Collapsed;
        foreach (bool dark in new[] { false, true }) { window.UseTheme(dark); _ = window.OpenWatch(); for (int i = 0; i < 3; i++) { Render(window, Path.Combine(files.Root, "x.png")); window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background); } Render(window, Path.Combine(files.Root, "preview-watch" + (dark ? "-dark" : "") + ".png")); }
        window.GetType().GetMethod("CloseSheet", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Invoke(window, [false]); window.UseTheme(false);
        Demo.Old = true; guard.SilentLimit = 0; Task.Run(guard.Reload).GetAwaiter().GetResult(); window.UseTheme(false); Render(window, Path.Combine(files.Root, "preview-stopped.png")); Demo.Old = false; Task.Run(guard.Reload).GetAwaiter().GetResult();
        foreach (double scale in new[] { 1.25, 1.5 }) Render(window, Path.Combine(files.Root, "preview-apps-" + (int)(scale * 100) + ".png"), scale);
        int links = 0;
        foreach (var link in Directory.GetFiles(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "*.lnk")) try { AppPaths.Resolve(link); links++; } catch { }
        int dry = Firewall.Write(Firewall.Policy(), Firewall.NewRule, Environment.ProcessPath, 1, true);
        var region = Task.Run(() => host.Region(guard.Settings, true)).Result.Region;
        var state = guard.State;
        File.WriteAllText(Path.Combine(files.Root, "test.txt"), string.Join(" / ",
            links + " links", region, Task.Run(host.CoreVersion).Result, "dry " + dry, "active " + guard.Settings.ActiveRegion, "regions " + string.Join(",", guard.Settings.ExpectedRegions),
            "port " + guard.Settings.ProxyPort, "firewall " + (state.Off ? "off" : "on"), "running " + guard.Running.Length, "dukou-rules " + (state.Rules == null ? "unreadable" : state.Rules.Length.ToString())));
        window.Dispose();
        return dry == Codes.Done && state.Rules != null ? Codes.Done : 9;
    }

    static void Render(Window window, string path, double scale = 2)
    {
        var panel = (FrameworkElement)window.Content;
        var size = new Size(window.Width, window.Height);
        panel.Measure(size); panel.Arrange(new Rect(size)); panel.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)(size.Width * scale), (int)(size.Height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(panel);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = File.Create(path);
        encoder.Save(output);
    }
}

sealed class Demo(string dir) : IHost
{
    sealed class Clash(string app, bool nodes) : IClash
    {
        public Task<ClashView> Look() => Task.FromResult(new ClashView("rule", new System.Collections.Generic.Dictionary<string, ProxyGroup> { ["渡口"] = new(nodes ? "渡口·SG" : "REJECT", []), ["渡口·检测"] = new("渡口·SG", []), ["渡口·SG"] = new(nodes ? "新加坡 01" : "REJECT", nodes ? ["REJECT", "新加坡 01", "新加坡 02", "新加坡 03"] : ["REJECT"]) }, 2, nodes ? [.. Enumerable.Range(0, 7).Select(i => new Connection("" + i, app, "", ["新加坡 01", "渡口·SG", "渡口"]))] : []));
        public Task Choose(string group, string option) => Task.CompletedTask;
        public Task ReloadList() => Task.CompletedTask;
        public Task Disconnect(string id) => Task.CompletedTask;
    }
    public static void Line(Shell window, Guard guard, bool nodes)
    {
        foreach (var i in guard.Items.Where(x => x.Mode == 1).Take(2)) i.UseEntry = true;
        var entry = new Entry(DataFiles.Default, (_, _) => Task.FromResult(new RegionResult("SG")), () => Path.Combine(DataFiles.Default.Root, "x", "l.txt"), _ => { });
        entry.Tick(new Clash(guard.Items[0].File, nodes), guard.Settings, guard.Items, guard.Targets).GetAwaiter().GetResult();
        window.GetType().GetField("entry", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SetValue(window, entry);
        window.GetType().GetMethod("ShowEntry", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Invoke(window, null);
    }
    public static Guard Make(DataFiles files)
    {
        string dir = Path.Combine(files.Root, "AnthropicClaude");
        foreach (var d in new[] { dir, Path.Combine(dir, "app-1.2.3"), Path.Combine(dir, "app-1.3.0") }) { Directory.CreateDirectory(d); File.WriteAllText(Path.Combine(d, "Claude.exe"), ""); }
        string claude = Path.Combine(dir, "Claude.exe");
        var items = new System.Collections.Generic.List<AppRule> { new() { File = claude, Mode = 1 } };
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), x86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        foreach (var f in new[] { pf + @"\Google\Chrome\Application\chrome.exe", x86 + @"\Microsoft\Edge\Application\msedge.exe", pf + @"\Mozilla Firefox\firefox.exe", pf + @"\7-Zip\7zFM.exe", pf + @"\Git\git-bash.exe", pf + @"\PowerShell\7\gone.exe" }) items.Add(new AppRule { File = f });
        items[2].Mode = 2; items[3].Mode = 1; items[3].ExpiresAt = DateTime.Now.AddMinutes(42).Ticks; items[5].Mode = 1;
        RuleStore.Save(files, items);
        File.WriteAllText(files.ClaudePath, claude);
        var g = new Guard(files, new Demo(dir));
        foreach (var t in new[] { "允许地区 · 新加坡 (SG)", "代理出口 · 新加坡", "Claude · 限制直连", "代理出口 · 新加坡 / ipinfo 无结果", "网卡地址变化，复查出口", "firefox · 临时规则到期，未能解除：没有通过管理员确认", "已恢复全部限制" }) g.Log.Add(t);
        g.Reload().GetAwaiter().GetResult(); g.Probe().GetAwaiter().GetResult();
        return g;
    }
    public Task<int> Elevate(Plan plan) => Task.FromResult(0);
    public FirewallState ReadFirewall()
    {
        FirewallRule R(string f, int m) => new(AppPaths.Key(f), f, m == 2 ? "*" : Firewall.ExceptThisComputer, true, 0);
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), x86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        return new([.. AppPaths.Family(Path.Combine(dir, "Claude.exe")).Select(f => R(f, 1)), R(x86 + @"\Microsoft\Edge\Application\msedge.exe", 2), R(pf + @"\Mozilla Firefox\firefox.exe", 1), R(@"C:\Old\tool.exe", 1)]);
    }
    public static bool Old;
    public WatchState ReadWatch()
    {
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), x86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var now = DateTime.UtcNow; var s = new WatchStatus { LastRun = now.AddMinutes(Old ? -9 : 0).AddSeconds(-20).Ticks };
        string claude = Path.Combine(dir, "Claude.exe"), edge = x86 + @"\Microsoft\Edge\Application\msedge.exe", fire = pf + @"\Mozilla Firefox\firefox.exe";
        s.Note(now.AddHours(-3), claude, WatchStatus.Resumed); s.Note(now.AddHours(-3), edge, WatchStatus.Resumed); s.Note(now.AddMinutes(-50), pf + @"\7-Zip\7zFM.exe", WatchStatus.Expired); s.Note(now.AddMinutes(-4), claude, WatchStatus.Refilled);
        return new(new WatchList { Rules = [new() { File = claude, Mode = 1 }, new() { File = edge, Mode = 2 }, new() { File = fire, Mode = 1 }] }, s);
    }
    public string[] RunningPrograms() => [];
    public Task<RegionResult> Region(Settings settings, bool fresh) => Task.FromResult(new RegionResult("SG", "1.1.1.1"));
    public Task<string> CoreVersion() => Task.FromResult("Mihomo v1.19.36");
}
