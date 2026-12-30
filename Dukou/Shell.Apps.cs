using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
namespace Dukou;

/// <summary>「应用」页：左边列表，右边详情。</summary>
public partial class Shell
{
    Row[] rows = [];
    AppRule Current => (Rows.SelectedItem as Row)?.Rule;
    int PickedMode => Mode1.IsChecked == true ? 1 : Mode2.IsChecked == true ? 2 : 0;

    /// <summary>第一次打开时，把常见的、正在运行的应用列出来，不加任何限制。</summary>
    void SuggestRunning()
    {
        string[] common = ["claude", "msedge", "chrome", "qq", "weixin", "wechat", "codex", "firefox", "code", "spotify"];
        foreach (var path in guard.Running.Where(p => common.Contains(Path.GetFileNameWithoutExtension(p).ToLowerInvariant()) && AppPaths.Allowed(p))) guard.Add(path);
        FillList(guard.Items.FirstOrDefault());
    }

    public void FillList(AppRule select)
    {
        Icons.RetryMissing();
        filling = true;
        rows = guard.Items.Where(x => x.File.Contains(Filter.Text.Trim(), StringComparison.OrdinalIgnoreCase)).Select(x => new Row(x, Paint)).ToArray();
        Rows.ItemsSource = rows;
        Rows.SelectedItem = rows.FirstOrDefault(x => x.Rule == select) ?? rows.FirstOrDefault();
        filling = false;
        EmptyText.Text = rows.Length > 0 ? "" : guard.Items.Count > 0 ? "没有找到" : "还没有应用。\n点右上角「添加应用」，或者从正在运行的里面选。";
        ShowCurrent();
    }

    void Search(object o, TextChangedEventArgs e) { if (!filling) FillList(Current); }
    void SelectRow(object o, SelectionChangedEventArgs e) { if (!filling) ShowCurrent(); }

    /// <summary>换了一个应用：把它现在的设置填进右边。</summary>
    void ShowCurrent()
    {
        var a = Current;
        filling = true;
        Details.Visibility = Seen(a != null);
        DetailIcon.Content = Rows.SelectedItem;
        DetailName.Text = a?.Name ?? "";
        (a?.Mode switch { 1 => Mode1, 2 => Mode2, _ => Mode0 }).IsChecked = true;
        ExitSwitch.IsChecked = a?.ExitOnFault ?? false;
        EntrySwitch.IsChecked = a?.UseEntry ?? false;
        Duration.SelectedIndex = Expiry.ToChoice(a?.ExpiresAt ?? 0);
        filling = false;
        ExplainMode();
        ShowState();
    }

    /// <summary>只刷新状态文字，不动用户正在选的选项。</summary>
    void ShowState()
    {
        foreach (var row in rows) row.Show(guard.Check(row.Rule));
        var a = Current;
        var check = guard.Check(a);
        if (a != null)
        {
            int places = guard.Targets(a).Count(File.Exists);
            DetailNote.Text = places > 1 ? "同时管 " + places + " 个版本位置" : Path.GetDirectoryName(a.File);
            DetailNote.ToolTip = string.Join("\n", guard.Targets(a));
            RuleShort.Text = check.Short;
            RuleDot.Fill = RuleShort.Foreground = Paint(check.Health switch { Health.Good => "Good", Health.Bad => "Warn", _ => "Quiet" });
            bool overdue = a.Mode != 0 && Expiry.Passed(a.ExpiresAt);
            string note = overdue ? guard.Watched ? "有效期已到，看守马上解除限制。" : "有效期已到，限制还没解除。选「跟随系统」再点「应用更改」。" : a.ExpiresAt != 0 ? "有效期" + (a.ExpiresAt > 0 ? "" : "：") + Expiry.Text(a.ExpiresAt) + "。" : "";
            RuleText.Text = (check.Health == Health.Bad || check.Short == "已暂停" ? check.Text + "。" : "") + note;
            RuleText.Visibility = Seen(RuleText.Text != "");
        }
        ShowButtons(check);
        int orphans = guard.Orphans.Length;
        OrphanBar.Visibility = Seen(orphans > 0);
        OrphanText.Text = "有 " + orphans + " 条渡口规则找不到对应的应用，仍在限制那些程序。";
        ShowClaudeRule();
        ShowSide();
    }

    void ShowButtons(RuleCheck check)
    {
        var a = Current;
        if (a == null) return;
        int mode = PickedMode;
        bool changed = mode != a.Mode || mode == 1 && (ExitSwitch.IsChecked == true) != a.ExitOnFault || mode != 0 && Duration.SelectedIndex != Expiry.ToChoice(a.ExpiresAt);
        bool renew = !changed && mode != 0 && Duration.SelectedIndex is 1 or 2, repair = !changed && check.Health == Health.Bad && check.Short != "程序不在";
        ApplyButton.Content = repair ? "修复规则" : renew ? "重新计时" : "应用更改";
        ApplyButton.IsEnabled = changed || repair || renew;
        UndoButton.IsEnabled = guard.CanUndo;
        ExitSwitch.IsEnabled = mode == 1;
        EntrySwitch.IsEnabled = mode == 1 && a.Mode == 1;
        EntrySwitch.Tag = a.Mode != 1 ? "要先应用「限制直连」" : "只用" + guard.Settings.ActiveName + "节点，没有就断开";
        Duration.IsEnabled = mode != 0;
    }

    void ModeChanged(object o, RoutedEventArgs e) { if (!filling) { if (PickedMode != 1) ExitSwitch.IsChecked = false; ExplainMode(); ShowButtons(guard.Check(Current)); } }
    void OptionChanged(object o, RoutedEventArgs e) => ShowButtons(guard.Check(Current));
    void DurationChanged(object o, SelectionChangedEventArgs e) { if (!filling) ShowButtons(guard.Check(Current)); }

    void ExplainMode() => ModeHelp.Text = PickedMode switch
    {
        1 => "不让它直接连外网，只能走本机代理。它得自己会用代理，否则会上不了网。",
        2 => "不让它新建对外连接。它仍可能经本机代理联网，因为 Windows 防火墙不拦本机端口。",
        _ => "电脑平时怎么上网，它就怎么上网。",
    };

    // ---- 添加 ----

    async Task AddPath(string file)
    {
        try
        {
            string path = AppPaths.Resolve(file);
            if (file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && !await Ask("添加这个程序？", "快捷方式指向：\n" + path + "\n\n规则对这个程序的全部窗口生效。", "添加")) return;
            var item = guard.Add(path);
            filling = true; Filter.Clear(); filling = false;
            FillList(item);
            Rows.ScrollIntoView(Rows.SelectedItem);
        }
        catch (Exception ex) { Say(ex.Message, false); }
    }

    static string PickFile(string filter, Window owner)
    {
        var dialog = new OpenFileDialog { InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), DereferenceLinks = false, Filter = filter };
        return dialog.ShowDialog(owner) == true ? dialog.FileName : null;
    }

    async void Add(object o, RoutedEventArgs e) { if (PickFile("程序和快捷方式|*.exe;*.lnk", this) is { } file) await AddPath(file); }

    async void PickRunning(object o, RoutedEventArgs e)
    {
        await guard.Reload();
        var choices = guard.Running.Where(p => AppPaths.Allowed(p) && !AppPaths.IsProxyCore(p)).OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase).Select(p => new Row(new AppRule { File = p }, Paint)).ToArray();
        var find = new TextBox { Tag = "搜索正在运行的程序", Margin = new Thickness(0, 0, 0, 10) };
        var list = new ListBox { Height = 330, ItemTemplate = (DataTemplate)FindResource("PickTemplate"), ItemsSource = choices };
        DockPanel.SetDock(find, Dock.Top);
        find.TextChanged += (_, _) => { list.ItemsSource = choices.Where(x => x.File.Contains(find.Text.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray(); if (list.Items.Count > 0) list.SelectedIndex = 0; };
        list.SelectionChanged += (_, _) => SheetAccept.IsEnabled = list.SelectedItem != null;
        list.MouseDoubleClick += (_, _) => { if (list.SelectedItem != null) CloseSheet(true); };
        var opened = Present("选择正在运行的应用", new DockPanel { Width = 500, Children = { find, list } }, "添加", focus: find);
        SheetAccept.IsEnabled = false;
        if (await opened && list.SelectedItem is Row row) await AddPath(row.File);
        SheetAccept.IsEnabled = true;
    }

    // ---- 需要管理员确认的操作 ----

    /// <summary>执行期间不让再点别的，结束后刷新列表并说明结果。</summary>
    public async Task Perform(Func<Task<Outcome>> work)
    {
        var a = Current;
        Root.IsEnabled = false;
        try
        {
            var outcome = await work();
            FillList(a);
            ShowStatus();
            Say(outcome.Text, outcome.Ok);
        }
        finally { Root.IsEnabled = true; }
    }

    async void Apply(object o, RoutedEventArgs e)
    {
        if (Current is not { } a) return;
        int mode = PickedMode;
        bool exit = mode == 1 && ExitSwitch.IsChecked == true;
        long expires = mode == 0 ? 0 : Expiry.FromChoice(Duration.SelectedIndex);
        int places = guard.Targets(a).Count(File.Exists);
        string preview = (mode == a.Mode ? "规则：" + a.ModeName : "规则：" + a.ModeName + " → " + AppRule.NameOf(mode)) + (mode == 0 ? "" : "\n有效期：" + Expiry.Text(expires)) + (exit ? "\n出口异常时：请它正常退出" : "")
            + (places > 1 ? "\n位置：" + places + " 个版本位置一起改" : "\n位置：" + a.File)
            + (guard.Settings.Paused ? "\n\n现在是暂停中，会先记下，恢复限制时一起生效。" : "")
            + (guard.Settings.Paused && guard.Watch == null ? "" : "\n\n接下来 Windows 会请你确认管理员权限。");
        if (await Ask("更改「" + a.Name + "」的网络规则？", preview, "继续")) await Perform(() => guard.Apply(a, mode, exit, expires));
    }

    async void Undo(object o, RoutedEventArgs e) { if (await Ask("撤销上一步？", "把最近一次改动恢复到改动之前。", "撤销")) await Perform(guard.Undo); }

    async void Remove(object o, RoutedEventArgs e)
    {
        if (Current is { } a && await Ask("移除「" + a.Name + "」？", a.Mode == 0 ? "只从列表里去掉，不会改动防火墙。" : "会同时删除它的防火墙规则，恢复跟随系统。", "移除", risky: true)) await Perform(() => guard.Remove(a));
    }

    async void CleanOrphans(object o, RoutedEventArgs e)
    {
        var apps = guard.Orphans.Select(x => x.Application).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (apps.Length > 0 && await Ask("清理残留规则？", "删除后，这些程序恢复跟随系统：\n\n" + string.Join("\n", apps.Take(8)) + (apps.Length > 8 ? "\n……共 " + apps.Length + " 个" : ""), "清理", risky: true)) await Perform(guard.CleanOrphans);
    }

    async void Pause15(object o, RoutedEventArgs e) => await Pause(15);
    async void Pause30(object o, RoutedEventArgs e) => await Pause(30);
    public async Task Pause(int minutes)
    {
        Restore();
        if (await Ask("暂停全部限制 " + minutes + " 分钟？", "暂停期间，所有应用都恢复跟随系统。到点自动恢复，也可以随时点「恢复限制」。\n\n" + (guard.Watched ? "后台看守会到点恢复，关掉渡口也可以，不用再确认。" : "自动恢复需要渡口开着，并会再请你确认一次管理员权限。"), "暂停", risky: true)) await Perform(() => guard.Pause(minutes));
    }
    async void ResumeAll(object o, RoutedEventArgs e) => await Perform(guard.Resume);
}
