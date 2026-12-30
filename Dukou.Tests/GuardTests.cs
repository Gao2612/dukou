namespace Dukou.Tests;

public class GuardTests : TempFolder
{
    readonly FakeHost host = new();
    Guard Start() => new(Files, host);

    async Task<(Guard, AppRule)> With(int mode, string name = "a.exe", long expires = 0, bool exit = false)
    {
        var g = Start(); var item = g.Add(Exe(name));
        Assert.True((await g.Apply(item, mode, exit, expires)).Ok);
        return (g, item);
    }

    [Fact]
    public async Task ApplyUndoRemove()
    {
        var (g, a) = await With(1);
        Assert.Equal(Health.Good, g.Check(a).Health);
        Assert.Equal(1, Start().Items[0].Mode);
        Assert.True((await g.Apply(a, 2, true, 0)).Ok); Assert.False(a.ExitOnFault); Assert.Equal("*", host.Policy.Rules.All.Single().RemoteAddresses);
        Assert.True(g.CanUndo); Assert.True((await g.Undo()).Ok); Assert.Equal(1, a.Mode); Assert.False(g.CanUndo); Assert.Equal(Health.Good, g.Check(a).Health);
        Assert.True((await g.Remove(a)).Ok); Assert.Empty(host.Policy.Rules.All); Assert.Empty(Start().Items);
    }

    [Fact]
    public async Task DecliningChangesNothing()
    {
        var (g, a) = await With(1);
        host.Decline = true;
        foreach (var act in new Func<Task<Outcome>>[] { () => g.Apply(a, 2, false, 0), () => g.Remove(a), () => g.Pause(15) })
        {
            var o = await act();
            Assert.False(o.Ok); Assert.True(o.Declined); Assert.Equal(1, a.Mode); Assert.False(g.Settings.Paused); Assert.Equal(Health.Good, g.Check(a).Health);
        }
        Assert.False(Start().Settings.Paused);
    }

    [Fact]
    public async Task PauseIsRecordedBeforeRulesAreDeleted()
    {
        var (g, a) = await With(1);
        host.BeforeElevate = () => Assert.True(Settings.Load(Files, out _).Paused);
        Assert.True((await g.Pause(15)).Ok);
        host.BeforeElevate = null;
        Assert.Empty(host.Policy.Rules.All); Assert.Equal("已暂停", g.Check(a).Short);
        // 关掉再打开也还记得，到点恢复。
        var again = Start(); again.Settings.PauseUntil = DateTime.Now.Ticks - 1;
        Assert.Empty(await again.Due()); Assert.False(again.Settings.Paused); Assert.Single(host.Policy.Rules.All); Assert.False(Start().Settings.Paused);
    }

    [Fact]
    public async Task DuePauseAsksOnceAndKeepsTheRecord()
    {
        var (g, _) = await With(1); await g.Pause(15);
        g.Settings.PauseUntil = 1; host.Decline = true; host.Plans.Clear();
        Assert.Single(await g.Due()); Assert.Empty(await g.Due()); Assert.Single(host.Plans); Assert.True(g.Settings.Paused);
        host.Decline = false; Assert.True((await g.Resume()).Ok); Assert.Single(host.Policy.Rules.All);
    }

    [Fact]
    public async Task ChangesWhilePausedWaitForResume()
    {
        var (g, a) = await With(1); var b = g.Add(Exe("b.exe")); await g.Pause(15); host.Plans.Clear();
        Assert.True((await g.Apply(b, 2, false, 0)).Ok); Assert.True((await g.Apply(a, 0, false, 0)).Ok);
        Assert.Empty(host.Plans); Assert.Empty(host.Policy.Rules.All);
        Assert.True((await g.Resume()).Ok); Assert.Single(host.Plans); Assert.Equal(b.File, host.Policy.Rules.All.Single().ApplicationName);
    }

    [Fact]
    public async Task SeveralExpiredRulesNeedOnePrompt()
    {
        var (g, a) = await With(1, expires: DateTime.Now.AddMinutes(30).Ticks);
        var b = g.Add(Exe("b.exe")); await g.Apply(b, 2, false, DateTime.Now.AddMinutes(30).Ticks);
        a.ExpiresAt = b.ExpiresAt = 1; host.Plans.Clear(); host.Decline = true;
        Assert.Single(await g.Due()); Assert.Empty(await g.Due()); Assert.Single(host.Plans); Assert.Equal(1, a.Mode);
        RuleStore.Save(Files, g.Items); host.Decline = false; g = Start();
        Assert.Empty(await g.Due()); Assert.Equal(2, host.Plans.Count); Assert.All(g.Items, x => Assert.Equal(0, x.Mode)); Assert.Empty(host.Policy.Rules.All);
    }

    [Fact]
    public async Task ExpiryDuringPauseIsNotRestored()
    {
        var (g, a) = await With(1, expires: DateTime.Now.AddMinutes(30).Ticks); await g.Pause(15);
        a.ExpiresAt = 1; host.Plans.Clear();
        Assert.Empty(await g.Due()); Assert.Empty(host.Plans); Assert.Equal(0, a.Mode);
    }

    [Fact]
    public async Task AppUpdateIsNoticedOnceAndFixedByApplying()
    {
        string stub = Exe("App", "app.exe"), v1 = Exe("App", "app-1.0.0", "app.exe");
        var g = Start(); var a = g.Add(stub); await g.Apply(a, 1, false, 0);
        Assert.Equal(new[] { stub, v1 }.Order(), host.Policy.Rules.All.Select(x => x.ApplicationName).Order());
        Assert.Empty(await g.Reconcile());
        string v2 = Exe("App", "app-1.1.0", "app.exe"); File.Delete(v1);
        Assert.Single(await g.Reconcile()); Assert.Empty(await g.Reconcile()); Assert.Equal("更新后没管到", g.Check(a).Short); Assert.Empty(g.Orphans);
        Assert.True((await g.Apply(a, 1, false, 0)).Ok); Assert.Equal(Health.Good, g.Check(a).Health);
        Assert.Equal(new[] { stub, v2 }.Order(), host.Policy.Rules.All.Select(x => x.ApplicationName).Order());
        Assert.Same(a, g.Find(v2)); Assert.Same(a, g.Add(v2));
    }

    [Fact]
    public async Task AuditTellsWhatIsWrong()
    {
        var (g, a) = await With(1); var rule = host.Policy.Rules.All.Single();
        async Task Expect(string want, Health health) { await g.Reload(); var c = g.Check(a); Assert.Equal(want, c.Short); Assert.Equal(health, c.Health); }
        rule.Enabled = false; await Expect("规则被改过", Health.Bad); rule.Enabled = true;
        host.Policy.FirewallEnabled[4] = false; await Expect("防火墙已关", Health.Bad); host.Policy.FirewallEnabled[4] = true;
        host.Policy.LocalPolicyModifyState = 1; await Expect("被策略覆盖", Health.Bad); host.Policy.LocalPolicyModifyState = 0;
        host.Policy.Rules.All.Clear(); await Expect("规则不见了", Health.Bad);
        host.Policy.Rules.Add(rule); File.Delete(a.File); await Expect("程序不在", Health.Bad);
        a.Mode = 0; await Expect("有残留", Health.Bad);
    }

    [Fact]
    public async Task OrphansAreRemovedTogether()
    {
        var g = Start();
        foreach (var n in new[] { "x.exe", "y.exe" }) Firewall.Write(host.Policy, () => new FakeRule(), Exe(n), 1);
        host.Policy.Rules.Add(new FakeRule { Name = "Dukou-手动", ApplicationName = "/z.exe" });
        await g.Reload(); Assert.Equal(3, g.Orphans.Length);
        Assert.True((await g.CleanOrphans()).Ok); Assert.Single(host.Plans); Assert.Equal("Dukou-手动", host.Policy.Rules.All.Single().Name);
    }

    [Fact]
    public async Task FaultsAskEachProcessOnceAndRespectPause()
    {
        var (g, a) = await With(1, exit: true);
        host.RegionNow = "JP";
        Assert.False((await g.Probe()).Tripped); Assert.Empty(g.ToClose());
        Assert.True((await g.Probe()).Tripped); Assert.Same(a, g.ToClose().Single());
        Assert.True(g.Faults.ShouldAsk(1)); Assert.False(g.Faults.ShouldAsk(1));
        Assert.False((await g.Probe()).Tripped); Assert.True(g.Faults.ShouldAsk(2));
        await g.Pause(15); Assert.Empty(g.ToClose());
        host.RegionNow = "SG"; await g.Probe(); Assert.False(g.Faults.ShouldAsk(3)); Assert.True(g.Last.Ok);
    }

    [Fact]
    public async Task FailureIsExplainedAndNotSaved()
    {
        var g = Start(); var a = g.Add(Exe("a.exe")); host.Policy.FirewallEnabled[1] = false;
        var o = await g.Apply(a, 1, false, 0); Assert.False(o.Ok); Assert.Contains("防火墙", o.Text); Assert.Equal(0, a.Mode); Assert.False(g.CanUndo);
        File.Delete(a.File); Assert.Contains("不存在", (await g.Apply(a, 1, false, 0)).Text);
    }

    [Fact]
    public async Task OneBadPathDoesNotBlockRestoringTheOthers()
    {
        var (g, a) = await With(1); await g.Pause(15);
        g.Items.Add(new AppRule { File = Exe("cmd.exe"), Mode = 1 }); g.Items.Add(new AppRule { File = Path.Combine(Root, "gone.exe"), Mode = 2 });
        Assert.True((await g.Resume()).Ok); Assert.Equal(a.File, host.Policy.Rules.All.Single().ApplicationName);
    }

    [Fact]
    public async Task ExitWarningNamesWhatStops()
    {
        var (g, _) = await With(1); Assert.Null(g.ExitWarning());
        await g.Pause(15); Assert.Contains("暂停", g.ExitWarning()); Assert.DoesNotContain("仍然生效", g.ExitWarning());
    }
}
