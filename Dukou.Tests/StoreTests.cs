namespace Dukou.Tests;

public class StoreTests : TempFolder
{
    void Put(string path, string text) { Directory.CreateDirectory(Files.Root); File.WriteAllText(path, text); }

    [Fact]
    public void ReadsFilesWrittenByOlderVersions()
    {
        // 0.2 只有前两个字段；0.4 的写法是一行、没有缩进。
        Put(Files.Rules, """[{"File":"/x/a.exe","Mode":1},{"File":"/x/b.exe","Mode":1,"ExitOnFault":true,"ExpiresAt":-639000000000000000}]""");
        var items = RuleStore.Load(Files, null, out var problem);
        Assert.Null(problem); Assert.Equal(2, items.Count); Assert.True(items[1].ExitOnFault); Assert.Equal(-639000000000000000, items[1].ExpiresAt);
        Put(Files.Settings, """{"ExpectedRegions":["sg","jp"],"ActiveRegion":"JP","ProxyPort":7898,"PauseUntil":639000000000000000,"以后的字段":1}""");
        var s = Settings.Load(Files, out problem);
        Assert.Null(problem); Assert.Equal("JP", s.ActiveRegion); Assert.Equal(7898, s.ProxyPort); Assert.Equal(639000000000000000, s.PauseUntil);
        s.Save(Files); Assert.Contains("以后的字段", File.ReadAllText(Files.Settings));
    }

    [Fact]
    public void BadValuesFallBackOneByOne()
    {
        Put(Files.Settings, """{"ExpectedRegions":["xyz",null,"us"],"ActiveRegion":"SG","ProxyPort":99999,"IntervalSeconds":1,"PauseUntil":-5}""");
        var s = Settings.Load(Files, out _);
        Assert.Equal(["US"], s.ExpectedRegions); Assert.Equal("US", s.ActiveRegion); Assert.Equal(7897, s.ProxyPort); Assert.Equal(30, s.IntervalSeconds); Assert.Equal(0, s.PauseUntil);
    }

    [Fact]
    public void BrokenListIsKeptAndRebuiltFromTheFirewall()
    {
        Put(Files.Rules, "[{\"File\":\"/x/a.e");
        var items = RuleStore.Load(Files, () => [new("Dukou-1", "/x/a.exe", Firewall.ExceptThisComputer, true, 0), new("Dukou-2", "/x/b.exe", "*", true, 0)], out var problem);
        Assert.NotNull(problem); Assert.Equal([1, 2], items.Select(x => x.Mode));
        Assert.Single(Directory.GetFiles(Files.Root, "rules.json.bad-*"));
    }

    [Fact]
    public void BrokenSettingsDoNotStopTheApp()
    {
        Put(Files.Settings, "{oops");
        Assert.Equal("SG", Settings.Load(Files, out var problem).ActiveRegion);
        Assert.NotNull(problem); Assert.Single(Directory.GetFiles(Files.Root, "settings.json.bad-*"));
    }

    [Fact]
    public void CleansOddEntries()
    {
        Put(Files.Rules, """[null,{"File":null},{"File":"/x/a.exe","Mode":0},{"File":"/X/A.exe","Mode":2},{"File":"/x/c.exe","Mode":9,"ExitOnFault":true}]""");
        var items = RuleStore.Load(Files, null, out _);
        Assert.Equal([2, 0], items.Select(x => x.Mode)); Assert.False(items[1].ExitOnFault);
    }

    [Fact]
    public void LogRotatesAndClassifies()
    {
        var log = new ActivityLog(Files, () => 200);
        for (int i = 0; i < 20; i++) log.Add("第 " + i + " 行\n第二行");
        Assert.True(File.Exists(Files.Log + ".old")); Assert.True(new FileInfo(Files.Log).Length < 400);
        log.Add("Claude · 临时规则到期，未能解除"); log.Add("QQ · 限制直连");
        var lines = log.Recent();
        Assert.Equal(LogLevel.Good, lines[0].Level); Assert.Equal(LogLevel.Warning, lines[1].Level); Assert.NotEqual("", lines[0].Time);
        Assert.Single(LogLine.Filter(lines, "claude 到期", true)); Assert.Empty(LogLine.Filter(lines, "qq", true));
        Assert.Equal(new LogLine("", "没有时间的旧行", LogLevel.Info), LogLine.Parse("没有时间的旧行"));
    }
}

public class RegionTests
{
    [Fact]
    public void NeedsBothSourcesToAgree()
    {
        Assert.True(Regions.Ok(Regions.Join("SG", "SG"), "SG"));
        foreach (var (a, b) in new[] { ("SG", ""), ("", "SG"), ("", ""), ("SG", "JP"), ("JP", "SG"), ("JP", "JP") }) Assert.False(Regions.Ok(Regions.Join(a, b), "SG"));
        Assert.Equal("新加坡 / 日本", Regions.Describe("SG / JP")); Assert.Equal("新加坡 / ipinfo 无结果", Regions.Describe("SG / ipinfo 无结果"));
    }

    class Web(Func<string, string> answer) : HttpMessageHandler
    {
        public int Ipinfo;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken c)
        {
            if (r.RequestUri.Host == "ipinfo.io") Interlocked.Increment(ref Ipinfo);
            string text = answer(r.RequestUri.Host);
            return Task.FromResult(new HttpResponseMessage(text == null ? System.Net.HttpStatusCode.TooManyRequests : System.Net.HttpStatusCode.OK) { Content = new StringContent(text ?? "") });
        }
        protected override void Dispose(bool disposing) { }
    }

    [Fact]
    public async Task ReusesIpinfoOnlyWhileTheExitStaysTheSame()
    {
        string ip = "1.1.1.1", cf = "SG", ii = "SG";
        var web = new Web(h => h == "ipinfo.io" ? ii : cf == null ? null : $"fl=1\nip={ip}\nloc={cf}\n");
        var probe = new RegionProbe();
        async Task Expect(string want, int calls, bool fresh = false) { Assert.Equal(want, (await probe.Check(web, fresh)).Region); Assert.Equal(calls, web.Ipinfo); }
        await Expect("SG", 1); await Expect("SG", 1);
        ii = null; await Expect("SG", 1); await Expect("SG / ipinfo 无结果", 2, true); await Expect("SG / ipinfo 无结果", 3);
        ii = "SG"; await Expect("SG", 4);
        ip = "2.2.2.2"; cf = ii = "JP"; await Expect("JP", 5);
        cf = null; await Expect("JP / Cloudflare 无结果", 6);
        ii = null; await Expect(Regions.Unknown, 7);
    }
}
