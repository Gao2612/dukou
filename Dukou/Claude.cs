using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
namespace Dukou;

/// <summary>Claude 专用页：找到程序、启动前检查、启动。</summary>
public partial class Shell
{
    string client;

    public void ShowClaude() => ToClaude(null, null);
    void ToRules(object o, RoutedEventArgs e) => SwitchPage(false);
    void ToClaude(object o, RoutedEventArgs e) { SwitchPage(true); DetectClaude(null, null); }

    void SwitchPage(bool claude)
    {
        RulesPage.Visibility = AddBtn.Visibility = RunBtn.Visibility = claude ? Visibility.Collapsed : Visibility.Visible;
        ClaudePage.Visibility = claude ? Visibility.Visible : Visibility.Collapsed;
        ClaudeTab.Background = (Brush)Resources[claude ? "SelBg" : "PanelBg"];
        RulesTab.Background = (Brush)Resources[claude ? "PanelBg" : "SelBg"];
    }

    void DetectClaude(object o, RoutedEventArgs e)
    {
        string saved = "";
        try { if (File.Exists(DataFiles.Default.ClaudePath)) saved = File.ReadAllText(DataFiles.Default.ClaudePath).Trim(); } catch { }
        client = WindowsHost.FindClaude(saved, guard.Running);
        ClientName.Text = client ?? "没找到桌面版，请安装后选择程序";
        StartClaude.IsEnabled = ConfigureClaude.IsEnabled = client != null;
        SandboxStatus.Text = File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Sandboxie-Plus\Start.exe")) ? "检测到 Sandboxie Plus，本入口未使用沙箱。" : "未启用沙箱 · 本机模式";
        if (Checks.Text == "") Checks.Text = "等待检测";
        LaunchResult.Text = "";
    }

    void LocateClaude(object o, RoutedEventArgs e)
    {
        if (PickFile("Claude Desktop 或快捷方式|*.exe;*.lnk", this) is not { } file) return;
        try
        {
            string path = AppPaths.Resolve(file);
            if (!WindowsHost.IsClaude(path)) throw new InvalidOperationException("请选择 Claude Desktop 的 Claude.exe，不能选择命令行工具。");
            if (!Ask("请确认这是你安装的 Claude Desktop。\n" + path, "绑定本机应用")) return;
            DataFiles.WriteAtomic(DataFiles.Default.ClaudePath, path);
            DetectClaude(null, null);
        }
        catch (Exception ex) { LaunchResult.Text = ex.Message; }
    }

    static bool Ready(bool region, string core, bool proxy) => region && core.StartsWith("Mihomo v", StringComparison.Ordinal) && proxy;

    void ShowChecks(string region, string core)
    {
        var s = guard.Settings;
        bool proxy = WindowsHost.SystemProxyMatches(s), ok = Regions.Ok(region, s.ActiveRegion);
        Checks.Text = "Clash　" + core + "\n系统代理　" + (proxy ? s.ProxyAddress : "未使用预期的 " + s.ProxyPort + " 端口") + "\n代理出口　" + (ok ? s.ActiveName : Regions.Describe(region)) + "    ·    " + (Ready(ok, core, proxy) ? "启动前检查通过" : "暂不启动");
    }

    void ClaudeRules(object o, RoutedEventArgs e)
    {
        if (!WindowsHost.IsClaude(client)) { DetectClaude(null, null); return; }
        SwitchPage(false);
        AddPath(client);
    }

    async void LaunchClaude(object o, RoutedEventArgs e)
    {
        string file = client;
        if (!WindowsHost.IsClaude(file)) { DetectClaude(null, null); return; }
        if (guard.Find(file) is { Mode: 2 } && !guard.Settings.Paused) { LaunchResult.Text = "这个应用当前已阻止出站。请先查看网络规则。"; return; }
        StartClaude.IsEnabled = false;
        LaunchResult.Text = "正在核对代理与出口…";
        try
        {
            await guard.Reload();
            if (guard.Running.Any(p => AppPaths.SameApp(file, p))) { LaunchResult.Text = "Claude 已在运行，未重复启动。"; return; }
            var (last, _) = await guard.Probe(true, false);
            ShowChecks(last.Region, last.Core);
            if (file != client || !Ready(last.Ok, last.Core, WindowsHost.SystemProxyMatches(guard.Settings))) { LaunchResult.Text = "未通过检查，Claude 没有启动。"; return; }
            if (!Ask("仅完成启动前检查，未验证应用实际走哪条线路。继续打开？\n" + file, "打开 Claude Desktop")) { LaunchResult.Text = "已取消启动。"; return; }
            if (!WindowsHost.SystemProxyMatches(guard.Settings) || file != client || !WindowsHost.IsClaude(file)) { LaunchResult.Text = "设置有变化，请重新检查。"; return; }
            using var started = Process.Start(new ProcessStartInfo(file) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(file) });
            LaunchResult.Text = "已请求 Windows 启动 Claude Desktop。";
            guard.Log.Add("Claude Desktop · 已请求启动");
        }
        catch (Exception ex) { LaunchResult.Text = ex.Message; }
        finally { StartClaude.IsEnabled = WindowsHost.IsClaude(client); }
    }
}
