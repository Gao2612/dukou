using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;
namespace Dukou;

/// <summary>主窗口：把 Guard 的状态显示出来，把点击变成对 Guard 的调用。判断和规则都不在这里。</summary>
public partial class Shell : Window, IDisposable
{
    readonly Guard guard;
    readonly DispatcherTimer timer;
    readonly Forms.NotifyIcon tray = new() { Text = "渡口 · 应用网络管理", Icon = System.Drawing.SystemIcons.Shield };
    bool dark, filling, checking, checkAgain;

    AppRule Current => (Rows.SelectedItem as Row)?.Rule;

    public Shell(Guard guard)
    {
        this.guard = guard;
        InitializeComponent();
        ApplyTheme();
        StopBad.Content = "连续两次异常时，请它正常退出";
        filling = true;
        foreach (var code in guard.Settings.ExpectedRegions) RegionBox.Items.Add(new ComboBoxItem { Content = Regions.Name(code), Tag = code });
        RegionBox.SelectedItem = RegionBox.Items.Cast<ComboBoxItem>().FirstOrDefault(x => (string)x.Tag == guard.Settings.ActiveRegion);
        filling = false;
        timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(guard.Settings.IntervalSeconds) };
        FillList(guard.Items.FirstOrDefault());
        DetectClaude(null, null);
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("打开渡口", null, (_, _) => Restore());
        menu.Items.Add("退出", null, (_, _) => Close());
        tray.ContextMenuStrip = menu;
        tray.DoubleClick += (_, _) => Restore();
        Loaded += OnLoaded;
        Closing += (_, e) =>
        {
            if (guard.Busy) { Result.Text = "正在等管理员确认，先处理那个窗口再退出。"; e.Cancel = true; return; }
            if (guard.ExitWarning() is { } warning && !Ask(warning, "退出渡口")) e.Cancel = true;
        };
        Closed += (_, _) => Dispose();
    }

    public void Dispose()
    {
        NetworkChange.NetworkAddressChanged -= NetworkChanged;
        SystemEvents.UserPreferenceChanged -= PreferenceChanged;
        timer.Stop();
        tray.Dispose();
        GC.SuppressFinalize(this);
    }

    async void OnLoaded(object sender, RoutedEventArgs e)
    {
        tray.Visible = true;
        timer.Tick += Refresh;
        timer.Start();
        NetworkChange.NetworkAddressChanged += NetworkChanged;
        SystemEvents.UserPreferenceChanged += PreferenceChanged;
        if (guard.StartupProblems.Count > 0) MessageBox.Show(this, string.Join("\n\n", guard.StartupProblems), "渡口", MessageBoxButton.OK, MessageBoxImage.Warning);
        await guard.Reload();
        if (guard.FirstRun) SuggestRunning();
        await Check();
    }

    /// <summary>第一次打开时，把常见的、正在运行的应用列出来，不加任何限制。</summary>
    void SuggestRunning()
    {
        string[] common = ["claude", "msedge", "chrome", "qq", "weixin", "wechat", "codex", "firefox", "code", "spotify"];
        foreach (var path in guard.Running.Where(p => common.Contains(Path.GetFileNameWithoutExtension(p).ToLowerInvariant()) && AppPaths.Allowed(p))) guard.Add(path);
        FillList(guard.Items.FirstOrDefault());
    }

    bool Ask(string text, string title, MessageBoxImage image = MessageBoxImage.Question) =>
        MessageBox.Show(this, text, title, MessageBoxButton.YesNo, image, MessageBoxResult.No) == MessageBoxResult.Yes;

    // ---- 外观 ----

    void PreferenceChanged(object s, UserPreferenceChangedEventArgs e)
    {
        if (e.Category == UserPreferenceCategory.General) Dispatcher.BeginInvoke(() => { ApplyTheme(); FillList(Current); });
    }

    void ApplyTheme()
    {
        dark = WindowsHost.DarkMode();
        void Set(string key, string light, string night) => Resources[key] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark ? night : light));
        Set("WndBg", "#FAFBFC", "#1E2226"); Set("WndFg", "#1B292F", "#E4E9EC"); Set("PanelBg", "#FFFFFF", "#262B30"); Set("PanelBg2", "#F7F9FA", "#22272B");
        Set("HeadBg", "#F5F7F8", "#2A3036"); Set("LineBrush", "#DAE1E4", "#3A4248"); Set("Muted", "#65757E", "#9AA6AD"); Set("SelBg", "#E2F1ED", "#1F3D38");
    }

    public void Restore() { Show(); WindowState = WindowState.Normal; Activate(); }
    void HideTray(object sender, RoutedEventArgs e) => Hide();
    void Balloon(string text) => tray.ShowBalloonTip(4000, "渡口", text, Forms.ToolTipIcon.Warning);

    // ---- 应用列表和右侧详情 ----

    void FillList(AppRule select)
    {
        Hint.Visibility = Filter.Text == "" ? Visibility.Visible : Visibility.Hidden;
        filling = true;
        var rows = guard.Items.Where(x => x.File.Contains(Filter.Text, StringComparison.OrdinalIgnoreCase)).Select(x => new Row(x, dark)).ToArray();
        Rows.ItemsSource = rows;
        Rows.SelectedItem = rows.FirstOrDefault(x => x.Rule == select) ?? rows.FirstOrDefault();
        filling = false;
        ShowCurrent();
    }

    void Search(object o, TextChangedEventArgs e) { if (Rows != null) FillList(Current); }
    void Select(object o, SelectionChangedEventArgs e) { if (!filling && Mode != null) ShowCurrent(); }

    void ShowCurrent()
    {
        var a = Current;
        TitleText.Text = a?.Name ?? "添加本机应用";
        Mode.IsEnabled = ApplyBtn.IsEnabled = RemoveBtn.IsEnabled = Duration.IsEnabled = a != null;
        Mode.SelectedIndex = a?.Mode ?? 0;
        StopBad.IsChecked = a?.ExitOnFault ?? false;
        Duration.SelectedIndex = Expiry.ToChoice(a?.ExpiresAt ?? 0);
        Result.Text = "";
        Explain(null, null);
        ShowState();
    }

    /// <summary>只刷新状态文字，不动用户正在选的选项。</summary>
    void ShowState()
    {
        var a = Current;
        UndoBtn.IsEnabled = guard.CanUndo;
        Actual.Text = a == null ? "" : "规则状态：" + guard.Check(a).Text;
        DetailInfo.Text = "上次检测 " + (guard.Last?.At.ToString("HH:mm:ss") ?? "—") + " · 允许地区 " + guard.Settings.ActiveName + " · 连续异常 " + guard.Faults.Count + " 次" + ExpiryLine(a);
        int orphans = guard.Orphans.Length;
        Orphans.Visibility = orphans == 0 ? Visibility.Collapsed : Visibility.Visible;
        OrphansText.Text = "发现 " + orphans + " 条渡口规则没有对应应用（残留），会一直生效。";
        long until = guard.Settings.PauseUntil;
        PauseState.Text = until <= 0 ? "" : DateTime.Now.Ticks >= until ? "暂停已到点，限制还没恢复，请点「恢复限制」" : "已暂停全部限制 · 至 " + new DateTime(until).ToString("HH:mm") + " 自动恢复";
    }

    static string ExpiryLine(AppRule a) => a == null || a.ExpiresAt == 0 ? "" : " · 有效期 " + (Expiry.Passed(a.ExpiresAt) ? "已到期，限制还没解除。选「跟随系统」再点「应用规则」即可解除" : Expiry.Text(a.ExpiresAt));

    void Explain(object o, SelectionChangedEventArgs e)
    {
        if (Help == null) return;
        StopBad.IsEnabled = Mode.SelectedIndex == 1;
        if (!StopBad.IsEnabled) StopBad.IsChecked = false;
        Help.Text = Mode.SelectedIndex switch
        {
            1 => "不让它直接连外网。它得自己会用本机代理，比如 Clash，否则可能上不了网。勾选上面一项后，连续两次没确认是" + guard.Settings.ActiveName + "出口，就会请求它关闭窗口。",
            2 => "不让它新建对外连接。已连上的可能还在，建议重开应用。它仍可能通过本机代理联网，其他程序不受影响。",
            _ => Current == null ? "选择桌面快捷方式、EXE 或正在运行的程序。" : "电脑平时怎么上网，它就怎么上网。想取消渡口对它的限制，选这个再点「应用规则」。",
        };
    }

    void AddPath(string file)
    {
        try
        {
            string path = AppPaths.Resolve(file);
            if (file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && !Ask("此快捷方式指向以下程序。规则对该程序的全部实例生效，不会运行快捷方式或使用其参数。\n\n" + path + "\n\n添加此程序？", "确认目标程序")) return;
            var item = guard.Add(path);
            Filter.Clear();
            FillList(item);
            Rows.ScrollIntoView(Rows.SelectedItem);
            Result.Text = path;
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "无法添加"); }
    }

    static string PickFile(string filter, Window owner)
    {
        var dialog = new OpenFileDialog { InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), DereferenceLinks = false, Filter = filter };
        return dialog.ShowDialog(owner) == true ? dialog.FileName : null;
    }

    void Add(object o, RoutedEventArgs e) { if (PickFile("程序和快捷方式|*.exe;*.lnk", this) is { } file) AddPath(file); }

    async void Running(object o, RoutedEventArgs e)
    {
        await guard.Reload();
        var paths = guard.Running.Where(AppPaths.Allowed).OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase).ToArray();
        var find = new TextBox { Padding = new Thickness(9), Margin = new Thickness(0, 0, 0, 10) };
        var ok = new Button { Content = "添加所选应用", Margin = new Thickness(0, 10, 0, 0), IsDefault = true };
        var list = new ListBox();
        DockPanel.SetDock(find, Dock.Top); DockPanel.SetDock(ok, Dock.Bottom);
        var w = new Window { Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner, Title = "选择正在运行的应用", Width = 670, Height = 480, Content = new DockPanel { Margin = new Thickness(15), Children = { find, ok, list } } };
        void Fill() => list.ItemsSource = paths.Where(p => p.Contains(find.Text, StringComparison.OrdinalIgnoreCase)).ToArray();
        void Accept() { if (list.SelectedItem != null) w.DialogResult = true; }
        Fill();
        find.TextChanged += (_, _) => Fill(); ok.Click += (_, _) => Accept(); list.MouseDoubleClick += (_, _) => Accept();
        if (w.ShowDialog() == true) AddPath((string)list.SelectedItem);
    }

    // ---- 需要管理员确认的操作 ----

    /// <summary>执行期间锁住窗口，结束后刷新列表并显示结果。</summary>
    async Task Perform(Func<Task<Outcome>> work)
    {
        var a = Current;
        IsEnabled = false;
        try
        {
            var outcome = await work();
            FillList(a);
            Result.Text = outcome.Text;
        }
        finally { IsEnabled = true; }
    }

    async void Apply(object o, RoutedEventArgs e)
    {
        if (Current is not { } a) return;
        int mode = Mode.SelectedIndex;
        bool exit = mode == 1 && StopBad.IsChecked == true;
        long expires = Expiry.FromChoice(Duration.SelectedIndex);
        int count = guard.Targets(a).Count(File.Exists);
        string preview = "即将变更：\n\n程序：\n" + a.File + (count > 1 ? "\n（连同它的其他版本位置，共 " + count + " 处）" : "")
            + "\n\n规则：" + a.ModeName + " → " + AppRule.NameOf(mode) + (mode == 0 ? "" : "\n有效期：" + Expiry.Text(expires)) + (exit ? "\n异常时：请求应用正常退出" : "")
            + (guard.Settings.Paused ? "\n\n现在是暂停中，会先记下，恢复限制时一起生效。" : "\n\n需要管理员权限确认，作用于该程序的全部实例。");
        if (Ask(preview, "确认网络规则")) await Perform(() => guard.Apply(a, mode, exit, expires));
    }

    async void Undo(object o, RoutedEventArgs e) { if (Ask("把最近一次改动恢复到改动之前？", "撤销上一步")) await Perform(guard.Undo); }

    async void Remove(object o, RoutedEventArgs e)
    {
        if (Current is { } a && Ask("从列表中移除「" + a.Name + "」？" + (a.Mode == 0 ? "" : "会同时删除它的防火墙规则，恢复跟随系统。"), "移除应用")) await Perform(() => guard.Remove(a));
    }

    async void CleanOrphans(object o, RoutedEventArgs e)
    {
        var apps = guard.Orphans.Select(x => x.Application).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (apps.Length > 0 && Ask("将删除这些程序的渡口防火墙规则，删除后它们恢复跟随系统：\n\n" + string.Join("\n", apps.Take(12)) + (apps.Length > 12 ? "\n……共 " + apps.Length + " 个" : ""), "清理残留规则")) await Perform(guard.CleanOrphans);
    }

    async void Pause15(object o, RoutedEventArgs e) => await Pause(15);
    async void Pause30(object o, RoutedEventArgs e) => await Pause(30);
    async Task Pause(int minutes)
    {
        if (Ask("暂停全部限制 " + minutes + " 分钟？\n\n会删除渡口写入的全部防火墙规则，暂停期间所有应用恢复跟随系统；到点自动恢复，也可随时点「恢复限制」。\n此操作需要管理员权限。", "暂停全部限制", MessageBoxImage.Warning)) await Perform(() => guard.Pause(minutes));
    }
    async void ResumeAll(object o, RoutedEventArgs e) => await Perform(guard.Resume);

    void RegionChanged(object o, SelectionChangedEventArgs e)
    {
        if (filling || RegionBox.SelectedItem is not ComboBoxItem { Tag: string code }) return;
        if (guard.SetRegion(code) is { } problem) Result.Text = problem;
        Explain(null, null);
        Refresh(null, null);
    }

    void Log(object o, RoutedEventArgs e)
    {
        string text = string.Join(Environment.NewLine, guard.Log.Recent().Select(x => x.Time + "    " + x.Text));
        if (text == "") text = "暂无活动";
        var copy = new Button { Content = "复制全部", Padding = new Thickness(10, 5, 10, 5) };
        var open = new Button { Content = "打开日志目录", Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(8, 0, 0, 0) };
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10), Children = { copy, open } };
        DockPanel.SetDock(bar, Dock.Top);
        var box = new TextBox { IsReadOnly = true, Padding = new Thickness(12), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Text = text, FontFamily = new FontFamily("Consolas"), FontSize = 12 };
        copy.Click += (_, _) => { try { Clipboard.SetText(text); } catch { } };
        open.Click += (_, _) => { try { Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + DataFiles.Default.Log + "\"") { UseShellExecute = true }); } catch { } };
        new Window { Title = "最近活动", Owner = this, Width = 640, Height = 440, WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = (Brush)Resources["PanelBg"], Content = new DockPanel { Margin = new Thickness(14), Children = { bar, box } } }.ShowDialog();
    }

    // ---- 定时检测 ----

    void NetworkChanged(object o, EventArgs e) => Dispatcher.BeginInvoke(() => { guard.Log.Add("网卡地址变化，复查出口"); Refresh(null, null); });
    async void Refresh(object o, EventArgs e) => await Check();

    /// <summary>检测期间又来了新的请求（切网、换地区、手动点）时，做完这次再补一次，不丢掉。</summary>
    async Task Check()
    {
        if (checking) { checkAgain = true; return; }
        checking = true;
        try
        {
            do { checkAgain = false; await CheckOnce(); } while (checkAgain);
        }
        catch (Exception e) { guard.Log.Add("检测出错：" + e.Message); Health.Text = "●  检测出错"; Health.Foreground = Brushes.DarkOrange; }
        finally { checking = false; }
    }

    async Task CheckOnce()
    {
        var modes = string.Join(',', guard.Items.Select(x => x.Mode));
        foreach (var notice in await guard.Due()) Balloon(notice);
        if (modes != string.Join(',', guard.Items.Select(x => x.Mode))) FillList(Current);
        foreach (var notice in await guard.Reconcile()) Balloon(notice);
        ShowState();
        var (last, tripped) = await guard.Probe();
        var s = guard.Settings;
        ShowChecks(last.Region, last.Core);
        Health.Text = last.Ok ? "●  " + s.ActiveName + "出口可达" : "●  出口 · " + Regions.Describe(last.Region);
        Health.Foreground = last.Ok ? Brushes.SeaGreen : Brushes.DarkOrange;
        Detail.Text = s.ProxyAddress + "    ·    " + last.Core;
        Foot.Text = $"{last.At:HH:mm:ss}   ·   允许 {s.ActiveName} · {s.ProxyAddress} · 每 {s.IntervalSeconds} 秒";
        ShowState();
        if (tripped) Balloon("连续两次未确认" + s.ActiveName + "出口，请检查代理。");
        await CloseFaulty();
    }

    async Task CloseFaulty()
    {
        var close = guard.ToClose().ToArray();
        if (close.Length == 0) return;
        foreach (var (id, path) in await Task.Run(() => WindowsHost.Programs().ToArray()))
            if (close.FirstOrDefault(a => guard.Targets(a).Contains(path, StringComparer.OrdinalIgnoreCase)) is { } a && guard.Faults.ShouldAsk(id) && WindowsHost.AskToClose(id)) guard.Log.Add("出口异常，已请求正常退出 " + a.Name);
    }
}
