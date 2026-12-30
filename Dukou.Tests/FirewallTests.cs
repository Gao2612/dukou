namespace Dukou.Tests;

public class FirewallTests : TempFolder
{
    static int Write(FakePolicy p, string file, int mode, bool dry = false) => Firewall.Write(p, () => new FakeRule(), file, mode, dry);

    [Theory, InlineData(1), InlineData(2)]
    public void Creates(int mode)
    {
        var p = new FakePolicy(); string file = Exe("a.exe");
        Assert.Equal(Codes.Done, Write(p, file, mode));
        Assert.True(Firewall.Matches(Assert.Single(Firewall.Read(p).Rules), mode));
        Assert.Equal(mode == 2, p.Rules.All[0].RemoteAddresses == "*");
    }

    public static TheoryData<string> Damages => ["disabled", "allow", "profiles", "remote", "direction", "protocol", "duplicate"];

    [Theory, MemberData(nameof(Damages))]
    public void RepairsEveryKindOfTampering(string kind)
    {
        foreach (int mode in new[] { 1, 2 })
        {
            var p = new FakePolicy(); string file = Exe("a.exe");
            Write(p, file, mode);
            var r = p.Rules.All[0];
            r.Tamper(x =>
            {
                if (kind == "disabled") x.Enabled = false;
                if (kind == "allow") x.Action = 1;
                if (kind == "profiles") x.Profiles = 1;
                if (kind == "remote") x.RemoteAddresses = "1.2.3.4";
                if (kind == "direction") x.Direction = 1;
                if (kind == "protocol") x.Protocol = 6;
            });
            if (kind == "duplicate") p.Rules.Add(new FakeRule { Name = r.Name, ApplicationName = file, Direction = 2, Action = 1 });
            else Assert.False(Firewall.Matches(Firewall.Read(p).Rules[0], mode));
            Assert.Equal(Codes.Done, Write(p, file, mode));
            Assert.True(Firewall.Matches(Assert.Single(Firewall.Read(p).Rules), mode));
        }
    }

    [Fact]
    public void RefusesOtherProgramsRuleAndClosedFirewall()
    {
        var p = new FakePolicy(); string file = Exe("a.exe");
        Write(p, file, 1);
        p.Rules.All[0].ApplicationName = "/other.exe";
        Assert.Equal(Codes.Conflict, Write(p, file, 2));
        Assert.Equal(Codes.Conflict, Write(p, file, 0));
        var off = new FakePolicy(); off.FirewallEnabled[2] = false;
        Assert.Equal(Codes.FirewallOff, Write(off, file, 1));
        Assert.Empty(off.Rules.All);
    }

    [Fact]
    public void DryRunChangesNothing()
    {
        var p = new FakePolicy(); string file = Exe("a.exe");
        Assert.Equal(Codes.Done, Write(p, file, 1, true));
        Assert.Empty(p.Rules.All);
    }

    [Fact]
    public void RemoveDeletesAllCopies()
    {
        var p = new FakePolicy(); string file = Exe("a.exe"), key = AppPaths.Key(file);
        for (int i = 0; i < 3; i++) p.Rules.Add(new FakeRule { Name = key, ApplicationName = file });
        Assert.Equal(Codes.Done, Write(p, file, 0));
        Assert.Empty(p.Rules.All);
    }
}

public class PlanTests : TempFolder
{
    static int Run(Plan plan, FakePolicy p) => plan.Run(p, () => new FakeRule());

    [Fact]
    public void ContentIsBoundToTheHash()
    {
        var args = new Plan { Set = [new() { File = "/x/a.exe", Mode = 1 }] }.Write(Root);
        Assert.Equal("--plan", args[0]);
        Assert.NotNull(Plan.Read(args[1], args[2]));
        File.WriteAllText(args[1], File.ReadAllText(args[1]).Replace("a.exe", "b.exe"));
        Assert.Null(Plan.Read(args[1], args[2]));
        Assert.Null(Plan.Read(Path.Combine(Root, "none.json"), args[2]));
    }

    [Fact]
    public void OneBadEntryStopsEverythingBeforeAnyChange()
    {
        string good = Exe("good.exe");
        foreach (var bad in new Plan.Entry[] { new() { File = Exe("cmd.exe"), Mode = 1 }, new() { File = Path.Combine(Root, "gone.exe"), Mode = 1 }, new() { File = Exe("x.txt"), Mode = 1 }, new() { File = good, Mode = 0 }, new() { File = "good.exe", Mode = 1 }, null })
        {
            var p = new FakePolicy();
            Assert.Equal(Codes.Refused, Run(new Plan { Clear = true, Set = [new() { File = good, Mode = 1 }, bad] }, p));
            Assert.Empty(p.Rules.All);
        }
        var q = new FakePolicy();
        q.Rules.Add(new FakeRule { Name = "Windows Update", ApplicationName = "x" });
        Assert.Equal(Codes.Refused, Run(new Plan { Remove = ["Windows Update"] }, q));
        Assert.Single(q.Rules.All);
    }

    [Fact]
    public void ClearOnlyTouchesOwnRules()
    {
        var p = new FakePolicy(); string file = Exe("a.exe");
        Run(new Plan { Set = [new() { File = file, Mode = 1 }] }, p);
        p.Rules.Add(new FakeRule { Name = "别人的规则", ApplicationName = file });
        Assert.Equal(Codes.Done, Run(new Plan { Clear = true }, p));
        Assert.Equal("别人的规则", Assert.Single(p.Rules.All).Name);
    }

    [Fact]
    public void OneFailureDoesNotStopTheRest()
    {
        var p = new FakePolicy(); string a = Exe("a.exe"), b = Exe("b.exe"), c = Exe("c.exe");
        p.Rules.FailOn = b;
        Assert.Equal(Codes.Partial, Run(new Plan { Set = [new() { File = a, Mode = 1 }, new() { File = b, Mode = 1 }, new() { File = c, Mode = 2 }] }, p));
        Assert.Equal([a, c], p.Rules.All.Select(x => x.ApplicationName));
    }
}
