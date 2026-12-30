using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
namespace Dukou;

/// <summary>「专用线路」页：示意图、接到 Clash Verge 的步骤、哪些应用在用。判断都在 Core 的 Entry 里。</summary>
public partial class Shell
{
    sealed record StepRow(string Number, string Name, string Text, Geometry Tick, Brush Back, Brush Front);
    sealed record EntryRow(Row Row, string Note, bool On);
    readonly Entry entry;

    IEnumerable<AppRule> EntryUsers => guard.Items.Where(x => x.UseEntry && x.Mode == 1);

    async Task CheckEntry(bool fresh)
    {
        using var clash = await WindowsHost.Clash();
        // 找 Clash Verge 的目录要扫一遍进程，还要读写文件，放到后台做；路径先在这里取好。
        var items = guard.Items.ToDictionary(x => x, guard.Targets);
        await Task.Run(() => entry.Tick(clash, guard.Settings, [.. items.Keys], x => items[x], fresh));
        ShowEntry();
    }

    async void ShutEntry() { if (!entry.Status.Open) return; using var clash = await WindowsHost.Clash(); await Entry.Shut(clash); }

    void ShowEntry()
    {
        var now = entry.Status;
        var s = guard.Settings;
        var users = EntryUsers.ToArray();
        bool open = now.Open, reached = now.State is not (EntryState.NoCore or EntryState.NotInstalled or EntryState.Outdated or EntryState.WrongMode or EntryState.Checking);

        StopIcon1.Content = new Row(users.FirstOrDefault() ?? new AppRule { File = "应用" }, Paint);
        StopName1.Text = users.Length == 0 ? "还没有应用" : users.Length + " 个应用";
        StopNote1.Text = users.Length == 0 ? "在右下角打开" : string.Join("、", users.Select(x => x.Name));
        StopNote2.Text = "127.0.0.1:" + s.EntryPort;
        StopName3.Text = s.ActiveName + "节点";
        StopNote3.Text = now.Nodes > 0 ? now.Nodes + " 个，自动选能用的" : now.State == EntryState.NoNodes ? "没有可用节点" : "—";
        StopNote3.ToolTip = now.Node == "" ? null : "现在用的是 " + now.Node;
        StopNote4.Text = open ? s.ActiveName : "断开";
        void Stop(Border box, System.Windows.Shapes.Path mark, bool on) { box.Background = Paint(on ? "Tint" : reached ? "WarnTint" : "Fill"); mark.Stroke = Paint(on ? "Accent" : reached ? "Warn" : "Quiet"); }
        Stop(StopBox2, StopMark2, reached); Stop(StopBox3, StopMark3, open || now.Nodes > 0 && reached); Stop(StopBox4, StopMark4, open);
        void Leg(System.Windows.Shapes.Line line, bool on) { line.Stroke = Paint(on ? "Accent" : reached ? "Warn" : "SwitchOff"); line.StrokeDashArray = on ? null : [2, 3]; }
        Leg(Leg1, reached); Leg(Leg2, open); Leg(Leg3, open);
        LegCut.Visibility = Seen(reached && !open);

        bool installed = now.State is not (EntryState.NoCore or EntryState.NotInstalled or EntryState.Outdated or EntryState.Checking), copied = installed || entry.CopiedCurrent(s);
        StepRow Step(int n, string name, string text, bool done) => new(done ? "" : n.ToString(), name, text, done ? (Geometry)FindResource("IconCheck") : null, Paint(done ? "Accent" : "Fill"), Paint(done ? "OnAccent" : "Quiet"));
        EntrySteps.ItemsSource = new[]
        {
            Step(1, "复制脚本", "只加入口、节点组和两条规则，不动订阅文件", copied),
            Step(2, "粘贴到「全局扩展脚本」，替换原来的内容", "在 Clash Verge 的「订阅」页，双击「全局扩展脚本」就能编辑。保存后生效", installed),
            Step(3, "等渡口核对", installed ? "入口、节点组、规则都在" : "保存后最多等 " + s.IntervalSeconds + " 秒，或点右上角重新检测", installed && now.State != EntryState.WrongMode),
        };
        CopyScriptButton.Content = installed ? "再复制一次" : "复制脚本";

        var apps = now.Apps ?? [];
        EntryApps.ItemsSource = guard.Items.Where(x => x.Mode == 1).Select(x =>
        {
            var found = apps.FirstOrDefault(a => a.Rule == x);
            string note = !x.UseEntry ? "走平常的 Clash 线路" : s.Paused ? "暂停中" : !open ? (reached ? "已断开" : "还没生效") : found == null ? "等待核对" : found.OnLine > 0 ? found.OnLine + " 条连接在线路上" : "现在没有连接";
            return new EntryRow(new Row(x, Paint), note, x.UseEntry);
        }).ToArray();
        EntryNote.Text = guard.Items.Any(x => x.Mode == 1) ? "靠 Clash 按程序分流。换了别的 Clash 配置、或切到全局模式，这条线路就管不住，渡口会在这里提示。" : "先到「应用」页把应用设成「限制直连」，才能走专用线路。";
        if (NavEntry.IsChecked == true) ShowStatus();
    }

    void SwitchEntry(AppRule item, bool on)
    {
        var outcome = guard.UseEntry(item, on);
        bool connected = entry.Status.State is not (EntryState.NoCore or EntryState.NotInstalled or EntryState.Outdated);
        Say(outcome.Ok && on && !connected ? "已记下。还要到「专用线路」页接到 Clash 才会生效" : outcome.Text, outcome.Ok);
        ShowCurrent();
        ShowEntry();
        Refresh(null, null);
    }

    void EntrySwitched(object o, RoutedEventArgs e) { if (Current is { } a) SwitchEntry(a, EntrySwitch.IsChecked == true); }
    void EntryAppSwitched(object o, RoutedEventArgs e) { if (o is CheckBox { DataContext: EntryRow row } box) SwitchEntry(row.Row.Rule, box.IsChecked == true); }

    async void CopyScript(object o, RoutedEventArgs e)
    {
        try { Clipboard.SetText(EntryScript.Build(guard.Settings)); entry.MarkCopied(guard.Settings); }
        catch (Exception) { Say("没能复制，剪贴板可能被别的程序占着，请再试一次", false); return; }
        ShowEntry();
        await Tell("脚本已复制", "1. 打开 Clash Verge 的「订阅」页。\n2. 双击「全局扩展脚本」。\n3. 全选、粘贴、保存。\n\n如果里面本来就有你自己写的脚本：只粘贴 dukou 那个函数，再把你原来 main 里的 return config; 改成 return dukou(config);");
        Refresh(null, null);
    }

    async void ShowScript(object o, RoutedEventArgs e)
    {
        var s = guard.Settings;
        string summary = "加进去的：\n· 两个只听本机的端口：" + s.EntryPort + " 是专用入口，" + (s.EntryPort + 1) + " 给渡口核对出口用\n· 每个候选地区一个节点组，以及一个叫「渡口」的总闸，默认断开\n· 两条规则：名单里的应用都交给总闸\n· 一个名单文件 " + EntryScript.ListFile + "，放在 Clash Verge 的数据目录\n\n不会改的：订阅文件、系统代理、你原来的节点组和规则。\n\n";
        await Tell("这份脚本改了什么", summary + EntryScript.Build(s));
    }

    async void ShowUndoScript(object o, RoutedEventArgs e)
    {
        const string text = "1. 在 Clash Verge 里打开「全局扩展脚本」，把内容换回原来的：\n\nfunction main(config, profileName) {\n  return config;\n}\n\n2. 保存，入口和节点组就都没了。\n\n点「撤掉」会把上面三行复制好，关掉所有应用的专用线路开关。名单文件会在你保存后自动删掉。防火墙里的限制不变。";
        if (!await Ask("撤掉专用线路", text, "撤掉", risky: true)) return;
        foreach (var item in EntryUsers.ToArray()) guard.UseEntry(item, false);
        entry.Forget();
        try { Clipboard.SetText("function main(config, profileName) {\n  return config;\n}\n"); Say("还原用的脚本已复制，粘贴到「全局扩展脚本」并保存就行"); }
        catch (Exception) { Say("已关掉开关。剪贴板被占着，请照刚才的三行手动改回", false); }
        ShowCurrent();
        ShowEntry();
        Refresh(null, null);
    }
}
