using System;
using System.Linq;
using System.Net.NetworkInformation;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
namespace Dukou;

/// <summary>
/// 主窗口：把 Guard 的状态显示出来，把点击变成对 Guard 的调用。判断和规则都不在这里。
/// 这个文件管窗口本身、换页和定时检测；各页在 Shell.Apps.cs、Shell.Entry.cs、Shell.Claude.cs、Shell.Log.cs，后台看守的状态在 Shell.Watch.cs，弹出的确认框在 Shell.Sheet.cs。
/// </summary>
public partial class Shell : Window, IDisposable
{
    readonly Guard guard;
    readonly DispatcherTimer timer;
    readonly Tray tray;
    bool filling, checking, checkAgain, leaving, loaded;

    public Shell(Guard guard)
    {
        this.guard = guard;
        filling = true;
        InitializeComponent();
        UseTheme(WindowsHost.DarkMode());
        foreach (var code in guard.Settings.ExpectedRegions) RegionBox.Items.Add(new ComboBoxItem { Content = Regions.Name(code), Tag = code });
        RegionBox.SelectedItem = RegionBox.Items.Cast<ComboBoxItem>().FirstOrDefault(x => (string)x.Tag == guard.Settings.ActiveRegion);
        filling = false;
        // 小屏幕或高缩放下，别让窗口比桌面还大。
        Width = Math.Max(MinWidth, Math.Min(Width, SystemParameters.WorkArea.Width - 24));
        Height = Math.Max(MinHeight, Math.Min(Height, SystemParameters.WorkArea.Height - 24));
        timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(guard.Settings.IntervalSeconds) };
        entry = new Entry(DataFiles.Default, WindowsHost.EntryRegion, WindowsHost.EntryList, guard.Log.Add, WindowsHost.Listening);
        tray = new Tray(guard, this);
        FillList(guard.Items.FirstOrDefault());
        FindClaude();
        NavApps.IsChecked = true;
        SourceInitialized += (_, _) => UseTheme(dark);
        StateChanged += (_, _) => Root.Margin = new Thickness(WindowState == WindowState.Maximized ? 8 : 0); // 最大化时系统会让窗口超出屏幕一圈
        Loaded += OnLoaded;
        Closing += OnClosing;
        Closed += (_, _) => Dispose();
    }

    public void Dispose()
    {
        NetworkChange.NetworkAddressChanged -= NetworkChanged;
        SystemEvents.UserPreferenceChanged -= PreferenceChanged;
        guard.Log.Changed -= LogChanged;
        timer.Stop();
        tray.Dispose();
        GC.SuppressFinalize(this);
    }

    async void OnLoaded(object sender, RoutedEventArgs e)
    {
        tray.Show();
        timer.Tick += Refresh;
        timer.Start();
        NetworkChange.NetworkAddressChanged += NetworkChanged;
        SystemEvents.UserPreferenceChanged += PreferenceChanged;
        guard.Log.Changed += LogChanged;
        if (guard.StartupProblems.Count > 0) await Tell("有文件读不出来", string.Join("\n\n", guard.StartupProblems));
        await guard.Reload();
        loaded = true;
        if (guard.FirstRun) SuggestRunning();
        await Check();
    }

    /// <summary>关机、注销时不弹确认，免得把关机拦住。</summary>
    public void LeaveQuietly() => leaving = true;

    async void OnClosing(object sender, System.ComponentModel.CancelEventArgs e)
    {
        if (leaving) return;
        if (guard.Busy) { e.Cancel = true; Say("正在等管理员确认，先处理那个窗口再退出", false); return; }
        if (guard.ExitWarning() is not { } warning) return;
        e.Cancel = true;
        Restore();
        if (await Ask("退出渡口？", warning, "退出", risky: true)) { leaving = true; Close(); }
    }

    // ---- 外观 ----

    bool dark;
    public void UseTheme(bool night)
    {
        dark = night;
        Theme.Apply(this, night);
        if (tray == null) return; // 构造到一半
        ShowState(); ShowChecks(); ShowStatus(); ShowEntry(); FilterLog(null, null);
    }
    Brush Paint(string key) => (Brush)Resources[key];

    void PreferenceChanged(object s, UserPreferenceChangedEventArgs e)
    {
        if (e.Category == UserPreferenceCategory.General) Dispatcher.BeginInvoke(() => { if (dark != WindowsHost.DarkMode()) UseTheme(!dark); });
    }

    public void Restore() { Show(); if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal; Activate(); }
    void HideToTray(object sender, RoutedEventArgs e) => Hide();
    void MinimizeWindow(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void ToggleMaximize(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    void CloseWindow(object sender, RoutedEventArgs e) => Close();

    // ---- 换页 ----

    void Navigate(object sender, RoutedEventArgs e)
    {
        bool apps = NavApps.IsChecked == true, line = NavEntry.IsChecked == true, claude = NavClaude.IsChecked == true, log = NavLog.IsChecked == true;
        PageTitle.Text = apps ? "应用" : line ? "专用线路" : claude ? "Claude" : "活动";
        AppsPage.Visibility = AppActions.Visibility = Seen(apps);
        EntryPage.Visibility = Seen(line);
        ClaudePage.Visibility = Seen(claude);
        LogPage.Visibility = LogActions.Visibility = Seen(log);
        StatusCard.Visibility = Seen(!log);
        if (line) ShowEntry();
        if (claude) FindClaude();
        if (log) FilterLog(null, null);
        ShowStatus();
    }

    static Visibility Seen(bool yes) => yes ? Visibility.Visible : Visibility.Collapsed;

    public void Open(string page) => (page switch { "entry" => NavEntry, "claude" => NavClaude, "log" => NavLog, _ => NavApps }).IsChecked = true;

    void Shortcuts(object sender, KeyEventArgs e)
    {
        if (Sheet.Visibility == Visibility.Visible) return;
        bool control = Keyboard.Modifiers == ModifierKeys.Control, typing = e.OriginalSource is TextBox;
        if (e.Key == Key.F5) Refresh(null, null);
        else if (control && e.Key is >= Key.D1 and <= Key.D9) { var pages = new[] { NavApps, NavEntry, NavClaude, NavLog }; if (e.Key - Key.D1 < pages.Length) pages[e.Key - Key.D1].IsChecked = true; }
        else if (control && e.Key == Key.F) { if (NavLog.IsChecked == true) LogFilter.Focus(); else { NavApps.IsChecked = true; Filter.Focus(); } }
        else if (control && e.Key == Key.N) { NavApps.IsChecked = true; Add(null, null); }
        else if (control && e.Key == Key.Z && !typing && guard.CanUndo) Undo(null, null);
        else if (e.Key == Key.Delete && !typing && NavApps.IsChecked == true && Current != null) Remove(null, null);
        else return;
        e.Handled = true;
    }

    // ---- 状态卡和侧栏 ----

    void ShowStatus()
    {
        var last = guard.Last;
        var s = guard.Settings;
        bool? good = last?.Ok;
        string title = last == null ? "正在检查出口" : last.Ok ? s.ActiveName + "出口正常" : last.Region == Regions.Unknown ? "查不到出口" : "出口不是" + s.ActiveName;
        string text = s.ProxyAddress + (last == null ? "" : "  ·  " + (last.Ok ? "" : Regions.Describe(last.Region) + "  ·  ") + last.Core + "  ·  " + last.At.ToString("HH:mm") + " 检测");
        if (NavClaude.IsChecked == true && last != null)
        {
            var (ready, missing) = ClaudeReady();
            good = ready;
            title = ready ? "可以打开 Claude" : "先不要打开 Claude";
            text = (ready ? "检查都通过" : "没通过：" + missing) + "  ·  " + last.At.ToString("HH:mm") + " 检测";
        }
        if (NavEntry.IsChecked == true)
        {
            var now = entry.Status;
            good = now.Open ? true : now.State == EntryState.Checking || now.State == EntryState.NotInstalled && !EntryUsers.Any() ? null : false;
            title = now.Title;
            text = now.Text;
        }
        ShowBadge(good, title, text);
        ShowSide();
    }

    void ShowBadge(bool? good, string title, string text)
    {
        StatusTitle.Text = title;
        StatusText.Text = text;
        StatusText.ToolTip = text;
        StatusBadge.Background = Paint(good == null ? "Fill" : good == true ? "Tint" : "WarnTint");
        StatusMark.Stroke = Paint(good == null ? "Quiet" : good == true ? "Good" : "Warn");
        StatusMark.Data = (Geometry)FindResource(good == null ? "IconRefresh" : good == true ? "IconCheck" : "IconAlert");
    }

    void ShowSide()
    {
        long until = guard.Settings.PauseUntil;
        bool paused = until > 0, due = paused && DateTime.Now.Ticks >= until;
        PauseTitle.Text = !paused ? "暂停全部限制" : due ? guard.Watched ? "暂停已到点，看守马上恢复限制" : "暂停已到点，限制还没恢复" : "已暂停，" + new DateTime(until).ToString("HH:mm") + " 自动恢复";
        PauseTitle.Foreground = Paint(paused ? "Warn" : "Quiet");
        PauseButtons.Visibility = Seen(!paused);
        ResumeButton.Visibility = Seen(paused);
        var state = guard.State;
        SideNote.Text = (!loaded && state.Rules == null ? "正在读防火墙" : state.Rules == null ? "读不到防火墙" : state.Off ? "Windows 防火墙没有全部开启" : "防火墙已开启") + "\n每 " + guard.Settings.IntervalSeconds + " 秒检测一次";
        SideNote.Foreground = Paint(state.Off ? "Warn" : "Quiet");
        ShowWatchCard();
        tray.ShowState();
    }

    void RegionChanged(object o, SelectionChangedEventArgs e)
    {
        if (filling || RegionBox.SelectedItem is not ComboBoxItem { Tag: string code }) return;
        if (guard.SetRegion(code) is { } problem) Say(problem, false);
        ShutEntry();
        ExplainMode();
        ShowBadge(null, "正在检查" + guard.Settings.ActiveName + "出口", guard.Settings.ProxyAddress);
        Refresh(null, null);
    }

    // ---- 定时检测 ----

    void NetworkChanged(object o, EventArgs e) => Dispatcher.BeginInvoke(() => { guard.Log.Add("网卡地址变化，复查出口"); Refresh(null, null); });
    public async void Refresh(object o, EventArgs e) => await Check();

    /// <summary>检测期间又来了新的请求（切网、换地区、手动点）时，做完这次再补一次，不丢掉。</summary>
    async Task Check()
    {
        if (checking) { checkAgain = true; return; }
        checking = true;
        try { do { checkAgain = false; await CheckOnce(); } while (checkAgain); }
        catch (Exception e) { guard.Log.Add("检测出错：" + e.Message); ShowBadge(false, "检测出错", e.Message); }
        finally { checking = false; }
    }

    async Task CheckOnce()
    {
        var modes = string.Join(',', guard.Items.Select(x => x.Mode));
        foreach (var notice in await guard.Due()) tray.Balloon(notice);
        if (modes != string.Join(',', guard.Items.Select(x => x.Mode))) FillList(Current);
        foreach (var notice in await guard.Reconcile()) tray.Balloon(notice);
        ShowState();
        var (_, tripped) = await guard.Probe();
        await CheckEntry(false);
        ShowChecks();
        ShowStatus();
        if (tripped) tray.Balloon("连续两次没确认是" + guard.Settings.ActiveName + "出口，请检查代理。");
        await CloseFaulty();
    }

    async Task CloseFaulty()
    {
        bool line = entry.Faults.Tripped && !guard.Settings.Paused;
        var close = guard.ToClose().Concat(EntryUsers.Where(x => line && x.ExitOnFault)).ToArray();
        if (close.Length == 0) return;
        foreach (var (id, path) in await Task.Run(() => WindowsHost.Programs().ToArray()))
            if (close.FirstOrDefault(a => guard.Targets(a).Contains(path, StringComparer.OrdinalIgnoreCase)) is { } a && (a.UseEntry ? entry.Faults : guard.Faults).ShouldAsk(id) && WindowsHost.AskToClose(id)) guard.Log.Add("出口异常，已请求正常退出 " + a.Name);
    }
}
