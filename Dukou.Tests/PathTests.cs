namespace Dukou.Tests;

public class PathTests : TempFolder
{
    [Fact]
    public void KeyNeverChanges()
    {
        // 规则名变了，用户防火墙里现有的规则就全成了残留。
        if (OperatingSystem.IsWindows()) Assert.Equal("Dukou-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData("C:\\APPS\\QQ.EXE"u8))[..24], AppPaths.Key(@"C:\Apps\qq.exe"));
        else Assert.Equal("Dukou-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData("/APPS/QQ.EXE"u8))[..24], AppPaths.Key("/Apps/qq.exe"));
        Assert.True(AppPaths.IsKey(AppPaths.Key("/x.exe")));
        Assert.False(AppPaths.IsKey("Dukou-手动建的"));
    }

    [Fact]
    public void SquirrelAppsCoverStubAndEveryVersion()
    {
        string stub = Exe("Claude", "claude.exe"), v1 = Exe("Claude", "app-1.2.3", "claude.exe"), v2 = Exe("Claude", "app-1.10.0", "claude.exe");
        Exe("Claude", "app-1.2.3", "other.exe"); Exe("Claude", "backup", "claude.exe");
        foreach (var start in new[] { stub, v1, v2 }) Assert.Equal(new[] { stub, v1, v2 }.Order(), AppPaths.Family(start).Order());
        Assert.True(AppPaths.SameApp(stub, v2)); Assert.True(AppPaths.SameApp(v1, v2));
        Assert.False(AppPaths.SameApp(stub, Path.Combine(Root, "Claude", "backup", "claude.exe")));
        Assert.False(AppPaths.SameApp(stub, Path.Combine(Root, "Claude", "app-1.2.3", "other.exe")));
    }

    [Fact]
    public void OrdinaryAppsStayAlone()
    {
        string a = Exe("QQ", "QQ.exe"); Exe("QQ", "resources", "app", "QQ.exe"); Exe("Other", "QQ.exe");
        Assert.Equal([a], AppPaths.Family(a, [Path.Combine(Root, "Other", "QQ.exe")]));
    }

    [Fact]
    public void StoreAppsMatchAcrossVersions()
    {
        const string old = @"C:\Program Files\WindowsApps\Claude_1.0.1.0_x64__abc123\app\Claude.exe", now = @"C:\Program Files\WindowsApps\Claude_1.0.2.0_x64__abc123\app\claude.exe";
        Assert.True(AppPaths.SameApp(old, now));
        Assert.Equal([old, now], AppPaths.Family(old, [now, @"C:\Program Files\WindowsApps\Claude_1.0.2.0_x64__zzz\app\claude.exe", @"C:\Program Files\WindowsApps\Claude_1.0.2.0_x64__abc123\app\helper.exe"]));
    }

    [Fact]
    public void SquirrelShortcutLeadsToTheProgram()
    {
        string stub = Exe("Discord", "Update.exe"), app = Exe("Discord", "app-1.0.9", "Discord.exe");
        Assert.Equal(app, AppPaths.SquirrelStart(stub, "--processStart Discord.exe"));
        Assert.Equal(app, AppPaths.SquirrelStart(stub, "--processStart \"Discord.exe\" --process-start-args x"));
        Assert.Null(AppPaths.SquirrelStart(stub, "--processStart ..\\evil.exe"));
        Assert.Null(AppPaths.SquirrelStart(stub, "--update"));
        Assert.Null(AppPaths.SquirrelStart(app, "--processStart Discord.exe"));
    }

    [Fact]
    public void RefusesWhatMustNotBeLimited()
    {
        foreach (var name in new[] { "cmd.exe", "Dukou.exe", "verge-mihomo.exe", "svchost.exe", "a.txt" }) Assert.False(AppPaths.Allowed(Exe(name)));
        Assert.False(AppPaths.Allowed(@"\\server\share\a.exe")); Assert.False(AppPaths.Allowed("a.exe")); Assert.False(AppPaths.Allowed(null));
        Assert.Throws<InvalidOperationException>(() => AppPaths.Resolve(Exe("sing-box.exe")));
        Assert.True(AppPaths.Allowed(Exe("sing-box.exe")));
        if (OperatingSystem.IsWindows()) Assert.False(AppPaths.Allowed(Environment.GetFolderPath(Environment.SpecialFolder.Windows) + @"\notepad.exe"));
    }
}

public class NameTests
{
    [Theory, InlineData("chrome", "Google Chrome", "Google Chrome"), InlineData("QQ", "", "QQ"), InlineData("app", "Electron", "app"), InlineData("tool", "A very long description of what this program does", "tool")]
    public void Pick(string plain, string told, string expected) => Assert.Equal(expected, ProgramNames.Pick(plain, told));
}

public class ExpiryTests
{
    static readonly long Now = new DateTime(2026, 12, 30, 12, 0, 0).Ticks, Boot = new DateTime(2026, 12, 30, 8, 0, 0).Ticks, Second = TimeSpan.TicksPerSecond;

    [Fact]
    public void Passes()
    {
        Assert.False(Expiry.Passed(0, Now, Boot));
        Assert.True(Expiry.Passed(Now, Now, Boot)); Assert.False(Expiry.Passed(Now + 1, Now, Boot));
        Assert.False(Expiry.Passed(-Boot, Now, Boot)); Assert.False(Expiry.Passed(-(Boot + 20 * Second), Now, Boot)); Assert.False(Expiry.Passed(-(Boot - 20 * Second), Now, Boot));
        Assert.True(Expiry.Passed(-(Boot - 120 * Second), Now, Boot));
    }

    [Fact]
    public void ChoiceRoundTrips() { for (int i = 0; i < 4; i++) Assert.Equal(i, Expiry.ToChoice(Expiry.FromChoice(i))); }
}

public class SystemProxyTests
{
    [Theory]
    [InlineData("127.0.0.1:7897", true), InlineData("http://127.0.0.1:7897", true), InlineData("localhost:7897", true), InlineData("[::1]:7897", true)]
    [InlineData("http=127.0.0.1:7897;https=127.0.0.1:7897;socks=127.0.0.1:7897", true), InlineData("socks=127.0.0.1:7897", true)]
    [InlineData("http=127.0.0.1:7897;https=127.0.0.1:8080", false), InlineData("http=127.0.0.1:7897", false)]
    [InlineData("127.0.0.1:78970", false), InlineData("10.0.0.1:7897", false), InlineData("", false), InlineData(null, false)]
    public void Matches(string server, bool expected) => Assert.Equal(expected, SystemProxy.Matches(server, new Settings()));
}
