using System.Xml.Linq;
namespace Dukou.Tests;

public class KeeperTests : TempFolder
{
    readonly FakeHost host = new() { Store = new() };
    static readonly DateTime Now = DateTime.UtcNow;
    List<FakeRule> Rules => host.Policy.Rules.All;
    WatchList List => host.Store.Read();
    int Do(Plan plan) => plan.Run(host.Policy, () => new FakeRule(), host.Store);
    static Plan.Entry Rule(string file, int mode = 1, long expires = 0) => new() { File = file, Mode = mode, ExpiresAt = expires };

    [Fact]
    public void PutsBackWhatIsMissingOrChanged()
    {
        string a = Exe("a.exe"), b = Exe("b.exe");
        Assert.Equal(Codes.Done, Do(new Plan { Set = [Rule(a), Rule(b, 2)] }));
        Assert.Equal(0, host.Keep(Now)); Assert.Empty(host.Store.ReadStatus().Events);
        Rules.RemoveAll(x => x.ApplicationName == a); Rules.Single().Enabled = false;
        Rules.Add(new FakeRule { Name = "Dukou-手动", ApplicationName = "/z.exe" });
        Assert.Equal(2, host.Keep(Now)); Assert.Equal(0, host.Keep(Now));
        Assert.True(Firewall.Holds(host.Policy, a, 1)); Assert.True(Firewall.Holds(host.Policy, b, 2)); Assert.Equal(3, Rules.Count);
        var s = host.Store.ReadStatus(); Assert.Equal(2, s.Events.Count); Assert.Equal(Now.Ticks, s.LastRun); Assert.Equal(Codes.Done, s.Problem);
    }

    [Fact]
    public void PauseHoldsUntilItsTimeThenRestores()
    {
        string a = Exe("a.exe"); Do(new Plan { Set = [Rule(a)] });
        Assert.Equal(Codes.Done, Do(new Plan { Clear = true, PauseUntil = DateTime.Now.AddMinutes(15).Ticks }));
        Assert.Empty(Rules); Assert.Equal(0, host.Keep(Now.AddMinutes(14))); Assert.Empty(Rules);
        Assert.Equal(1, host.Keep(Now.AddMinutes(16))); Assert.Single(Rules); Assert.False(List.Paused);
        Do(new Plan { Clear = true }); Assert.Equal(0, host.Keep(Now.AddYears(1))); Assert.Empty(Rules);
        Do(new Plan { Resume = true, Set = [Rule(a)] }); Assert.False(List.Paused); Assert.Single(Rules);
    }

    [Fact]
    public void TemporaryRulesEndByTimeOrRestart()
    {
        string a = Exe("a.exe"), b = Exe("b.exe"), c = Exe("c.exe");
        Do(new Plan { Set = [Rule(a, 1, DateTime.Now.AddMinutes(30).Ticks), Rule(b, 1, -Expiry.Boot), Rule(c)] });
        Assert.Equal(0, host.Keep(Now.AddMinutes(29))); Assert.Equal(1, host.Keep(Now.AddMinutes(31)));
        Assert.Equal([b, c], Rules.Select(x => x.ApplicationName)); Assert.Equal(2, List.Rules.Count);
        host.Store.Rebooted = true;
        Assert.Equal(1, host.Keep(Now)); Assert.Equal([c], Rules.Select(x => x.ApplicationName));
    }

    [Fact]
    public void RestartIsNoticedEvenWhenTheUserIsFasterThanTheKeeper()
    {
        string a = Exe("a.exe"), b = Exe("b.exe");
        Do(new Plan { Set = [Rule(a, 1, -Expiry.Boot)] }); host.Store.Rebooted = true;
        Do(new Plan { Set = [Rule(b, 1, -Expiry.Boot)] });
        Assert.Equal([b], List.Rules.Select(x => x.File)); Assert.Equal([b], Rules.Select(x => x.ApplicationName));
    }

    [Fact]
    public void ClosedFirewallIsReportedNotOpened()
    {
        Do(new Plan { Set = [Rule(Exe("a.exe"))] }); host.Policy.FirewallEnabled[2] = false; Rules.Clear();
        Assert.Equal(0, host.Keep(Now)); Assert.Equal(Codes.FirewallOff, host.Store.ReadStatus().Problem); Assert.False(host.Policy.FirewallEnabled[2]);
        host.Policy.FirewallEnabled[2] = true; Assert.Equal(1, host.Keep(Now)); Assert.Equal(Codes.Done, host.Store.ReadStatus().Problem);
    }

    [Fact]
    public void OneFailingRuleDoesNotStopTheOthers()
    {
        string a = Exe("a.exe"), b = Exe("b.exe"); Do(new Plan { Set = [Rule(a), Rule(b)] }); Rules.Clear(); host.Policy.Rules.FailOn = a;
        Assert.Equal(1, host.Keep(Now)); Assert.Equal(b, Rules.Single().ApplicationName); Assert.Equal(Codes.Error, host.Store.ReadStatus().Problem);
    }

    [Fact]
    public void ListFollowsOnlyWhatSucceeded()
    {
        string a = Exe("a.exe"), b = Exe("b.exe"); Do(new Plan { Set = [Rule(a)] });
        host.Policy.Rules.FailOn = b;
        Assert.NotEqual(Codes.Done, Do(new Plan { Set = [Rule(b)] })); Assert.Equal([a], List.Rules.Select(x => x.File));
        Assert.Equal(Codes.Refused, Do(new Plan { Set = [Rule(Exe("cmd.exe"))] })); Assert.Equal([a], List.Rules.Select(x => x.File));
        host.Policy.FirewallEnabled[1] = false;
        Assert.Equal(Codes.FirewallOff, Do(new Plan { Set = [Rule(a, 2)] })); Assert.Equal(1, List.Rules.Single().Mode);
        Assert.Equal(Codes.Done, Do(new Plan { Remove = [AppPaths.Key(a)] })); Assert.Empty(List.Rules); Assert.Empty(Rules);
        using (host.Store.Lock()) Assert.Equal(Codes.Busy, Do(new Plan { Set = [Rule(a)] }));
    }

    [Fact]
    public void TaskDefinitionsAreWellFormed()
    {
        const string program = @"C:\Program Files\Dukou\Dukou.Keeper.exe";
        XNamespace n = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        var change = XDocument.Parse(WatchTask.Xml(program, true)); var minute = XDocument.Parse(WatchTask.Xml(program, false));
        foreach (var x in new[] { change, minute }) { Assert.Equal("S-1-5-18", x.Descendants(n + "UserId").Single().Value); Assert.Equal(program, x.Descendants(n + "Command").Single().Value); Assert.Equal("false", x.Descendants(n + "DisallowStartIfOnBatteries").Single().Value); }
        Assert.Contains(program, XDocument.Parse(change.Descendants(n + "Subscription").Single().Value).Descendants("Select").First().Value);
        Assert.Equal("PT1M", minute.Descendants(n + "Interval").Single().Value);
    }
}

/// <summary>渡口和看守一起工作：该谁做的归谁，管理员窗口只在用户自己动手时出现。</summary>
public class WatchedGuardTests : TempFolder
{
    readonly FakeHost host = new() { Store = new() };
    Guard Start() { host.Keep(DateTime.UtcNow); return new(Files, host); }
    List<FakeRule> Rules => host.Policy.Rules.All;

    [Fact]
    public async Task PauseEndsWithoutAskingAgain()
    {
        var g = Start(); var a = g.Add(Exe("a.exe")); await g.Apply(a, 1, false, 0);
        Assert.True((await g.Pause(15)).Ok); Assert.Empty(Rules); Assert.Equal(2, host.Plans.Count); Assert.Null(g.ExitWarning());
        host.Keep(DateTime.UtcNow.AddMinutes(16)); host.Keep(DateTime.UtcNow);
        Assert.Empty(await g.Due()); Assert.Equal(2, host.Plans.Count); Assert.False(g.Settings.Paused); Assert.Single(Rules);
    }

    [Fact]
    public async Task ChangesMadeWhilePausedSurviveTheRestore()
    {
        var g = Start(); var a = g.Add(Exe("a.exe")); var b = g.Add(Exe("b.exe")); var c = g.Add(Exe("c.exe"));
        await g.Apply(a, 1, false, 0); await g.Apply(b, 1, false, 0); await g.Pause(15);
        Assert.True((await g.Apply(a, 0, false, 0)).Ok); Assert.True((await g.Remove(b)).Ok); Assert.True((await g.Apply(c, 2, false, 0)).Ok); Assert.Empty(Rules);
        host.Keep(DateTime.UtcNow.AddMinutes(16));
        Assert.Equal(c.File, Rules.Single().ApplicationName);
    }

    [Fact]
    public async Task ExpiredRuleIsTakenOffTheListByTheKeeper()
    {
        var g = Start(); var a = g.Add(Exe("a.exe")); await g.Apply(a, 1, true, DateTime.Now.AddMinutes(30).Ticks);
        host.Plans.Clear(); a.ExpiresAt = 1;
        Assert.Empty(await g.Due()); Assert.Equal(1, a.Mode);
        host.Keep(DateTime.UtcNow.AddMinutes(31)); host.Keep(DateTime.UtcNow);
        Assert.Empty(await g.Due()); Assert.Equal(0, a.Mode); Assert.Empty(host.Plans); Assert.Empty(Rules); Assert.Equal(0, Start().Items[0].Mode);
    }

    [Fact]
    public async Task TakesOverWhenTheKeeperIsSilent()
    {
        var g = Start(); g.SilentLimit = 0; var a = g.Add(Exe("a.exe")); await g.Apply(a, 1, false, 0); await g.Pause(15);
        host.Store.WriteStatus(new() { LastRun = DateTime.UtcNow.AddMinutes(-10).Ticks }); g.Settings.PauseUntil = 1; host.Plans.Clear();
        Assert.Empty(await g.Due()); Assert.Single(host.Plans); Assert.Single(Rules); Assert.False(g.Settings.Paused); Assert.False(g.Watched); Assert.False(host.Store.Read().Paused);
        host.Keep(DateTime.UtcNow); await g.Due(); Assert.True(g.Watched);
    }

    [Fact]
    public async Task StatusSaysWhatTheKeeperIsDoing()
    {
        host.Store.WriteStatus(new() { LastRun = DateTime.UtcNow.Ticks });
        var g = new Guard(Files, host); g.SilentLimit = 0; var now = DateTime.UtcNow;
        Assert.Equal((Health.Good, "后台看守正常", "刚刚看过"), g.WatchSummary(now));
        host.Policy.FirewallEnabled[1] = false; await g.Apply(g.Add(Exe("a.exe")), 1, false, 0); host.Store.WriteStatus(new() { LastRun = now.Ticks, Problem = Codes.FirewallOff }); await g.Reload();
        Assert.Equal((Health.Bad, "看守遇到问题"), (g.WatchSummary(now).Health, g.WatchSummary(now).Title));
        host.Store.WriteStatus(new() { LastRun = now.AddMinutes(-8).Ticks }); await g.Reload();
        Assert.Equal((Health.Bad, "后台看守停了", "8 分钟前看过"), g.WatchSummary(now));
        host.Store = null; await g.Reload(); Assert.Equal(Health.None, g.WatchSummary(now).Health);
    }

    [Fact]
    public async Task RefillsShowUpInTheActivityOnce()
    {
        var g = Start(); var a = g.Add(Exe("a.exe")); await g.Apply(a, 1, false, 0); await g.Due();
        int Lines() => g.Log.Recent().Count(x => x.Text.Contains("看守已补回"));
        Rules.Clear(); host.Keep(DateTime.UtcNow.AddSeconds(1)); await g.Due(); await g.Due(); Assert.Equal(1, Lines());
        // 渡口关着时补的，下次打开不重复记。
        Rules.Clear(); host.Keep(DateTime.UtcNow.AddSeconds(2)); g = new(Files, host); await g.Due(); Assert.Equal(1, Lines());
    }

    [Fact]
    public async Task LeavingWhilePausedMentionsTheEntryLine()
    {
        var g = Start(); var a = g.Add(Exe("a.exe")); await g.Apply(a, 1, false, 0); g.UseEntry(a, true); Assert.Null(g.ExitWarning());
        await g.Pause(15); Assert.Contains("专用线路要等下次打开渡口", g.ExitWarning());
        host.Keep(DateTime.UtcNow.AddMinutes(16)); host.Keep(DateTime.UtcNow); await g.Due(); Assert.True(a.UseEntry); Assert.Null(g.ExitWarning());
    }

    [Fact]
    public async Task UndoAndUpdateReachTheList()
    {
        string stub = Exe("App", "app.exe"), v1 = Exe("App", "app-1.0.0", "app.exe");
        var g = Start(); var a = g.Add(stub); await g.Apply(a, 1, false, 0); await g.Apply(a, 2, false, 0); await g.Undo();
        Assert.All(host.Store.Read().Rules, x => Assert.Equal(1, x.Mode)); Assert.Equal(2, host.Store.Read().Rules.Count);
        string v2 = Exe("App", "app-1.1.0", "app.exe"); File.Delete(v1); await g.Apply(a, 1, false, 0);
        Assert.Equal(new[] { stub, v2 }.Order(), host.Store.Read().Rules.Select(x => x.File).Order());
    }
}
