using System.Text.RegularExpressions;
namespace Dukou.Tests;

public class EntryScriptTests
{
    static readonly Settings Settings = new();

    [Theory]
    [InlineData("SG", "🇸🇬 新加坡 01", true), InlineData("SG", "sg-02 IEPL", true), InlineData("SG", "狮城 x2", true), InlineData("SG", "日本 01", false), InlineData("SG", "msgpack", false)]
    [InlineData("US", "US-LA", true), InlineData("US", "Plus 会员", false), InlineData("US", "Russia 01", false), InlineData("US", "剩余流量：10G", false), InlineData("SE", "SE 01", true), InlineData("SE", "Seoul", false)]
    public void NodeNames(string region, string node, bool expected) => Assert.Equal(expected, Regex.IsMatch(node, EntryScript.Filter(region)));

    static bool Hits(string file, string program) => Regex.IsMatch(program, EntryScript.Rule(file)["PROCESS-PATH-REGEX,".Length..], RegexOptions.IgnoreCase);

    [Fact]
    public void ListRulesFollowAppUpdates()
    {
        const string root = @"C:\Users\高, a#b\AppData\Local\AnthropicClaude\", store = @"C:\Program Files\WindowsApps\Claude_1.0.2.0_x64__abc123\app\Claude.exe";
        foreach (var from in new[] { root + "claude.exe", root + @"app-1.2.3\claude.exe" })
        {
            Assert.True(Hits(from, root + "claude.exe")); Assert.True(Hits(from, root + @"app-1.9.0\CLAUDE.exe"));
            Assert.False(Hits(from, root + @"app-1.9.0\x\claude.exe")); Assert.False(Hits(from, root + "claudexexe")); Assert.False(Hits(from, @"D:\" + root + "claude.exe"));
            Assert.Equal(1, EntryScript.Rule(from).Count(c => c == ','));
            Assert.DoesNotContain('#', EntryScript.Rule(from));
        }
        Assert.True(Hits(store, store)); Assert.True(Hits(store, store.Replace("1.0.2.0", "1.0.10.0"))); Assert.False(Hits(store, store.Replace("abc123", "zzz"))); Assert.False(Hits(store, store + ".bak"));
        Assert.Single(EntryScript.List([root + "claude.exe", root + @"app-1.2.3\claude.exe"]).Trim().Split('\n'));
        Assert.True(Hits(@"C:\Program Files (x86)\QQ+\QQ.exe", @"c:\program files (x86)\qq+\qq.exe"));
    }

    [Fact]
    public void ScriptIsFailClosed()
    {
        string script = EntryScript.Build(Settings);
        Assert.Contains("proxies: [\"REJECT\"], \"include-all\": true", script);
        Assert.Contains("const names = [\"REJECT\"", script);
        Assert.Contains("127.0.0.1", script); Assert.Contains("17899", script); Assert.Contains("17900", script);
        Assert.NotEqual(EntryScript.Fingerprint(Settings), EntryScript.Fingerprint(new Settings { ExpectedRegions = ["SG"] }));
    }
}

public class EntryTests : TempFolder
{
    sealed class FakeClash : IClash
    {
        public string Mode = "rule";
        public Dictionary<string, ProxyGroup> Groups = new()
        {
            ["渡口"] = new("REJECT", ["REJECT", "渡口·SG", "渡口·JP"]), ["渡口·检测"] = new("REJECT", ["REJECT", "渡口·SG", "渡口·JP"]),
            ["渡口·SG"] = new("新加坡 01", ["REJECT", "新加坡 01"]), ["渡口·JP"] = new("日本 01", ["REJECT", "日本 01"]), ["默认"] = new("日本 01", ["日本 01"]),
        };
        public int? Listed = 0;
        public Func<int> OnReload;
        public List<Connection> Connections = [];
        public List<string> Touched = [];
        public Task<ClashView> Look() => Task.FromResult(new ClashView(Mode, new Dictionary<string, ProxyGroup>(Groups), Listed, [.. Connections]));
        public Task Choose(string group, string option) { Touched.Add(group); Groups[group] = Groups[group] with { Now = option }; return Task.CompletedTask; }
        public Task ReloadList() { if (OnReload != null) Listed = OnReload(); return Task.CompletedTask; }
        public Task Disconnect(string id) { Connections.RemoveAll(x => x.Id == id); return Task.CompletedTask; }
        public string Gate => Groups["渡口"].Now;
    }

    readonly FakeClash clash = new();
    readonly Settings settings = new();
    readonly List<string> log = [];
    string region = "SG";
    string ListFile => Path.Combine(Root, "verge", "dukou-apps.txt");
    AppRule[] items;
    Entry entry;

    public EntryTests()
    {
        items = [new() { File = "/apps/claude.exe", Mode = 1, UseEntry = true }, new() { File = "/apps/qq.exe", Mode = 1 }];
        entry = new Entry(Files, (_, _) => Task.FromResult(new RegionResult(region)), () => ListFile, log.Add);
        clash.OnReload = () => File.ReadAllLines(ListFile).Length;
    }

    Task<EntryStatus> Tick() => entry.Tick(clash, settings, items, x => [x.File]);

    [Fact]
    public async Task OpensOnlyAfterTheExitIsConfirmed()
    {
        region = Regions.Unknown;
        Assert.Equal(EntryState.Blocked, (await Tick()).State); Assert.Equal("REJECT", clash.Gate);
        region = "SG";
        Assert.True((await Tick()).Open); Assert.Equal("渡口·SG", clash.Gate); Assert.Equal(1, clash.Listed);
        region = "SG / ipinfo 无结果";
        Assert.Equal("渡口·SG", clash.Gate); await Tick(); Assert.Equal("渡口·SG", clash.Gate); Assert.Equal(EntryState.Blocked, (await Tick()).State); Assert.Equal("REJECT", clash.Gate);
        region = "SG"; Assert.True((await Tick()).Open);
        region = "JP"; Assert.Equal(EntryState.Blocked, (await Tick()).State); Assert.Equal("REJECT", clash.Gate);
        Assert.DoesNotContain("默认", clash.Touched);
    }

    [Fact]
    public async Task NoNodesStaysClosed()
    {
        await Tick();
        clash.Groups["渡口·SG"] = new("REJECT", ["REJECT"]);
        clash.Connections = [new("1", "/apps/claude.exe", "", ["新加坡 01", "渡口·SG", "渡口"])];
        Assert.Equal(EntryState.NoNodes, (await Tick()).State); Assert.Equal("REJECT", clash.Gate); Assert.Empty(clash.Connections);
    }

    [Fact]
    public async Task ChangingRegionClosesFirst()
    {
        await Tick(); settings.ActiveRegion = "JP"; region = Regions.Unknown;
        await Tick(); Assert.Equal("REJECT", clash.Gate);
        region = "JP"; Assert.True((await Tick()).Open); Assert.Equal("渡口·JP", clash.Gate);
        settings.ActiveRegion = "KR"; Assert.Equal(EntryState.Outdated, (await Tick()).State);
    }

    [Fact]
    public async Task ResultForTheOldRegionIsDiscarded()
    {
        entry = new Entry(Files, (s, _) => { s.ActiveRegion = "JP"; return Task.FromResult(new RegionResult("SG")); }, () => ListFile, log.Add);
        Assert.Equal(EntryState.Checking, (await Tick()).State); Assert.Equal("REJECT", clash.Gate);
    }

    [Fact]
    public async Task TroubleTalkingToClashIsNotOpen()
    {
        await Tick(); clash.OnReload = () => throw new IOException("x"); clash.Listed = 5;
        Assert.False((await Tick()).Open);
    }

    [Fact]
    public async Task StrayConnectionsAreCut()
    {
        clash.Connections = [new("1", "/apps/claude.exe", "", ["日本 01", "默认"]), new("2", "/apps/claude.exe", "", ["新加坡 01", "渡口·SG", "渡口"]), new("3", "/apps/qq.exe", "", ["日本 01", "默认"]), new("4", "", "", ["默认"])];
        var status = await Tick();
        Assert.Equal(["2", "3", "4"], clash.Connections.Select(x => x.Id)); var app = Assert.Single(status.Apps); Assert.Equal(1, app.OnLine); Assert.Equal(1, app.Cut);
    }

    [Fact]
    public async Task PauseEmptiesTheList()
    {
        await Tick(); Assert.NotEqual("", File.ReadAllText(ListFile));
        settings.PauseUntil = 1; await Tick(); Assert.Equal("", File.ReadAllText(ListFile)); Assert.Equal(0, clash.Listed);
    }

    [Fact]
    public async Task SaysWhatIsMissing()
    {
        Assert.Equal(EntryState.NoCore, (await entry.Tick(null, settings, items, x => [x.File])).State);
        clash.Mode = "global"; Assert.Equal(EntryState.WrongMode, (await Tick()).State); clash.Mode = "rule";
        clash.OnReload = () => 0; clash.Listed = 0; Assert.Equal(EntryState.Outdated, (await Tick()).State);
        clash.Listed = null; Assert.Equal(EntryState.NotInstalled, (await Tick()).State);
        Assert.Equal(log.Distinct().Count(), log.Count);
    }

    [Fact]
    public async Task UndoingCleansUp()
    {
        entry.MarkCopied(settings); await Tick(); Assert.True(entry.CopiedCurrent(settings)); Assert.True(File.Exists(ListFile));
        items[0].UseEntry = false; entry.Forget();
        await Tick(); Assert.Equal("", File.ReadAllText(ListFile)); // 脚本还在，只清空
        clash.Listed = null; await Tick(); Assert.False(File.Exists(ListFile));
        await Tick(); Assert.False(File.Exists(ListFile));
    }

    [Fact]
    public void ListFileAppearsOnlyWhenNeeded()
    {
        Assert.False(entry.WriteList([])); Assert.False(File.Exists(ListFile));
        entry.MarkCopied(settings); Assert.True(entry.WriteList([])); Assert.False(entry.WriteList([]));
        Assert.Null(new Entry(Files, null, () => null, log.Add).WriteList(["/x.exe"]));
    }
}
