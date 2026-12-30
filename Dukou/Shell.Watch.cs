using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
namespace Dukou;

/// <summary>后台看守的状态：侧栏里的小卡片，点开看它最近做过的事。</summary>
public partial class Shell
{
    sealed record WatchFact(string Name, string Value, Brush Brush, Visibility LineVisibility);
    sealed record WatchEvent(Row Row, string What, string Time);
    sealed record WatchDetails(string Text, List<WatchFact> Facts, WatchEvent[] Events) { public Visibility EmptyVisibility => Seen(Events.Length == 0); }

    void ShowWatchCard()
    {
        var (health, title, text) = guard.WatchSummary(DateTime.UtcNow);
        WatchTitle.Text = title;
        WatchText.Text = text;
        WatchTitle.Foreground = Paint(health == Health.Bad ? "Warn" : "Ink");
        WatchDot.Fill = Paint(health switch { Health.Good => "Good", Health.Bad => "Warn", _ => "SwitchOff" });
        System.Windows.Automation.AutomationProperties.SetName(WatchCard, title);
        System.Windows.Automation.AutomationProperties.SetHelpText(WatchCard, text);
    }

    async void ShowWatch(object o, RoutedEventArgs e)
    {
        await guard.Reload();
        ShowState();
        await OpenWatch();
    }

    public System.Threading.Tasks.Task OpenWatch()
    {
        var (health, title, text) = guard.WatchSummary(DateTime.UtcNow);
        if (guard.Watch is not { } watch)
            return Tell(title, "用安装程序装渡口，才会带上后台看守。\n\n装了以后，规则被删或被改会自动补回；关着渡口，暂停和临时规则到点也会处理，不用你再确认。");
        var facts = new List<WatchFact>();
        void Add(string name, string value, string brush = "Ink") => facts.Add(new(name, value, Paint(brush), Seen(facts.Count > 0)));
        bool problem = health == Health.Bad && guard.Watched;
        Add("上次检查", watch.Status.LastRun == 0 ? "还没有" : Local(watch.Status.LastRun).ToString("M 月 d 日 HH:mm:ss"), health == Health.Bad && !problem ? "Warn" : "Ink");
        if (problem) Add("遇到的问题", text, "Warn");
        Add("看着的应用", guard.Items.Count(x => watch.For(x).Any()) + " 个");
        Add("现在", watch.List.PauseUntil switch { 0 => "正在守着规则", > 0 and var until => "暂停中，" + Local(until).ToString("HH:mm") + " 恢复", _ => "暂停中，等你恢复" });
        string about = guard.Watched ? "每分钟检查一次；规则被删或被改，一两秒内补回。关着渡口也照常。" : "它有几分钟没动静了。渡口开着时会先替它处理，到点要你确认一次管理员权限。重新运行一次安装程序就能修好。";
        var events = watch.Status.Events.Select(x => new WatchEvent(new Row(new AppRule { File = x.File }, Paint), x.What, Local(x.At).ToString(Local(x.At).Date == DateTime.Today ? "HH:mm:ss" : "M 月 d 日 HH:mm"))).ToArray();
        return Present(title, new ContentControl { Content = new WatchDetails(about, facts, events), ContentTemplate = (DataTemplate)FindResource("WatchTemplate"), Focusable = false }, "知道了", cancel: false);
    }

    static DateTime Local(long utc) => new DateTime(utc, DateTimeKind.Utc).ToLocalTime();
}
