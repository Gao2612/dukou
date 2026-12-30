using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
namespace Dukou;

/// <summary>「Claude」页：找到程序、启动前检查、启动。</summary>
public partial class Shell
{
    sealed record CheckRow(string Name, string Value, bool Ok, Brush Brush, Visibility LineVisibility);
    string client;

    void FindClaude()
    {
        string saved = "";
        try { if (File.Exists(DataFiles.Default.ClaudePath)) saved = File.ReadAllText(DataFiles.Default.ClaudePath).Trim(); } catch { }
        client = WindowsHost.FindClaude(saved, guard.Running);
        ClaudeIcon.Content = new Row(new AppRule { File = client ?? "Claude" }, Paint);
        ClaudeFile.Text = client ?? "没找到桌面版，安装后点「重新查找」或「选择程序」";
        ClaudeFile.ToolTip = client;
        LaunchButton.IsEnabled = ClaudeRuleButton.IsEnabled = client != null;
        ShowClaudeRule();
        ShowChecks();
    }

    void FindClaudeAgain(object o, RoutedEventArgs e) { FindClaude(); Say(client == null ? "还是没找到，请点「选择程序」" : "找到了", client != null); }

    async void LocateClaude(object o, RoutedEventArgs e)
    {
        if (PickFile("Claude Desktop 或快捷方式|*.exe;*.lnk", this) is not { } file) return;
        try
        {
            string path = AppPaths.Resolve(file);
            if (!WindowsHost.IsClaude(path)) throw new InvalidOperationException("请选 Claude Desktop 的 Claude.exe，不能选命令行工具。");
            if (!await Ask("用这个 Claude？", path, "确定")) return;
            DataFiles.WriteAtomic(DataFiles.Default.ClaudePath, path);
            FindClaude();
        }
        catch (Exception ex) { Say(ex.Message, false); }
    }

    List<CheckRow> ClaudeChecks()
    {
        var last = guard.Last;
        var s = guard.Settings;
        var list = new List<CheckRow>();
        void Add(string name, string value, bool ok) => list.Add(new(name, value, ok, Paint(last == null ? "SwitchOff" : ok ? "Good" : "Warn"), Seen(list.Count > 0)));
        bool proxy = WindowsHost.SystemProxyMatches(s);
        Add("Clash 内核", last?.Core ?? "等待检测", last?.Core.StartsWith("Mihomo v", StringComparison.Ordinal) == true);
        Add("系统代理", proxy ? s.ProxyAddress : "没有指向 " + s.ProxyAddress, proxy);
        if (client != null && guard.Find(client) is { UseEntry: true } && !s.Paused) Add("专用线路", entry.Status.Title, entry.Status.Open);
        else Add("代理出口", last == null ? "等待检测" : Regions.Describe(last.Region), last?.Ok == true);
        return list;
    }

    (bool Ready, string Missing) ClaudeReady()
    {
        var bad = ClaudeChecks().Where(x => !x.Ok).Select(x => x.Name).ToArray();
        return (bad.Length == 0, string.Join("、", bad));
    }

    void ShowChecks() => Checks.ItemsSource = ClaudeChecks();

    void ShowClaudeRule()
    {
        var item = client == null ? null : guard.Find(client);
        var check = guard.Check(item);
        ClaudeMode.Text = item?.ModeName ?? "还没添加";
        ClaudeMode.Foreground = Paint(item?.Mode switch { 1 => "Accent", 2 => "Danger", _ => "Quiet" });
        ClaudeRule.Text = item == null ? "—" : check.Short;
        ClaudeRule.Foreground = Paint(check.Health switch { Health.Good => "Good", Health.Bad => "Warn", _ => "Quiet" });
    }

    async void ClaudeRules(object o, RoutedEventArgs e)
    {
        if (!WindowsHost.IsClaude(client)) { FindClaude(); return; }
        NavApps.IsChecked = true;
        await AddPath(client);
    }

    async void LaunchClaude(object o, RoutedEventArgs e)
    {
        string file = client;
        if (!WindowsHost.IsClaude(file)) { FindClaude(); return; }
        if (guard.Find(file) is { Mode: 2 } && !guard.Settings.Paused) { Say("Claude 现在是「阻止出站」，先去改规则再打开", false); return; }
        LaunchButton.IsEnabled = false;
        LaunchButton.Content = "正在核对代理和出口…";
        try
        {
            await guard.Reload();
            if (guard.Running.Any(p => AppPaths.SameApp(file, p))) { Say("Claude 已经在运行"); return; }
            await guard.Probe(true, false);
            await CheckEntry(true);
            ShowChecks();
            ShowStatus();
            if (file != client || !ClaudeReady().Ready) { Say("没通过检查，Claude 没有打开", false); return; }
            if (!await Ask("打开 Claude？", "检查都通过了。这只是打开前的检查，不代表它之后每条连接都走这条线路。", "打开")) return;
            if (file != client || !WindowsHost.IsClaude(file) || !ClaudeReady().Ready) { Say("刚才设置有变化，请重新检查", false); return; }
            using var started = Process.Start(new ProcessStartInfo(file) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(file) });
            guard.Log.Add("Claude Desktop · 已请求启动");
            Say("已请 Windows 打开 Claude");
        }
        catch (Exception ex) { Say(ex.Message, false); }
        finally { LaunchButton.Content = "检查并打开 Claude"; LaunchButton.IsEnabled = WindowsHost.IsClaude(client); }
    }
}
