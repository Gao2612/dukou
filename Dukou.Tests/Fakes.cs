using System.Collections;
namespace Dukou.Tests;

/// <summary>模拟的防火墙规则。已生效的规则改方向或协议会被拒绝，按真实防火墙最严的情况来。</summary>
public class FakeRule
{
    int direction = 1, protocol = 256;
    public bool Live;
    public string Name { get; set; }
    public string ApplicationName { get; set; }
    public string RemoteAddresses { get; set; } = "*";
    public int Direction { get => direction; set { if (Live && value != direction) throw new InvalidOperationException("direction"); direction = value; } }
    public int Protocol { get => protocol; set { if (Live && value != protocol) throw new InvalidOperationException("protocol"); protocol = value; } }
    public int Action { get; set; } = 1;
    public int Profiles { get; set; } = 0x7fffffff;
    public bool Enabled { get; set; }
    /// <summary>绕过限制直接改，模拟别的程序动过这条规则。</summary>
    public void Tamper(Action<FakeRule> change) { bool live = Live; Live = false; change(this); Live = live; }
}

public class FakeRules : IEnumerable
{
    public readonly List<FakeRule> All = [];
    public string FailOn;
    public void Add(object rule) { var r = (FakeRule)rule; if (r.ApplicationName == FailOn) throw new InvalidOperationException("add"); r.Live = true; All.Add(r); }
    public void Remove(string name) { int i = All.FindIndex(x => x.Name == name); if (i >= 0) All.RemoveAt(i); }
    public object Item(string name) => All.First(x => x.Name == name);
    public IEnumerator GetEnumerator() => All.ToArray().GetEnumerator();
}

public class FakePolicy
{
    public FakeRules Rules { get; } = new();
    public Dictionary<int, bool> FirewallEnabled { get; } = new() { [1] = true, [2] = true, [4] = true };
    public int LocalPolicyModifyState { get; set; }
}

public class FakeHost : IHost
{
    public readonly FakePolicy Policy = new();
    public readonly List<Plan> Plans = [];
    public bool Decline;
    public int? ForceCode;
    public string[] Running = [];
    public string RegionNow = "SG";
    public Action BeforeElevate;
    /// <summary>null 表示没装看守。</summary>
    public FakeStore Store;
    public WatchState ReadWatch() => Store?.Read() is { } list ? new(list, Store.ReadStatus() ?? new()) : null;
    public int Keep(DateTime utc) => Keeper.Run(Policy, () => new FakeRule(), Store, utc);

    public Task<int> Elevate(Plan plan)
    {
        BeforeElevate?.Invoke();
        Plans.Add(plan);
        if (Decline) throw new OperationCanceledException();
        if (ForceCode is { } code) return Task.FromResult(code);
        // 和真的一样走一遍文件与哈希。
        string folder = Directory.CreateTempSubdirectory("plan").FullName;
        try { var args = plan.Write(folder); return Task.FromResult(Plan.Read(args[1], args[2]).Run(Policy, () => new FakeRule(), Store)); }
        finally { Directory.Delete(folder, true); }
    }
    public FirewallState ReadFirewall() => Firewall.Read(Policy);
    public string[] RunningPrograms() => Running;
    public Task<RegionResult> Region(Settings settings, bool fresh) => Task.FromResult(new RegionResult(RegionNow, "1.1.1.1"));
    public Task<string> CoreVersion() => Task.FromResult("Mihomo v1");
}

/// <summary>内存里的名单。和真的一样存成文字，读出来的是新的一份。</summary>
public class FakeStore : IWatchStore
{
    string list = DataFiles.Format(new WatchList()), status;
    public bool Held;
    public bool Rebooted { get; set; }
    public WatchList Read() => DataFiles.Parse<WatchList>(list);
    public void Write(WatchList value) { Assert.True(Held); list = DataFiles.Format(value); if (value.UsesBoot) Rebooted = false; }
    public WatchStatus ReadStatus() => status == null ? null : DataFiles.Parse<WatchStatus>(status);
    public void WriteStatus(WatchStatus value) => status = DataFiles.Format(value);
    public IDisposable Lock() { if (Held) throw new TimeoutException(); Held = true; return new Release(this); }
    sealed class Release(FakeStore store) : IDisposable { public void Dispose() => store.Held = false; }
}

/// <summary>每个测试一个临时目录，里面可以造假的 EXE。</summary>
public abstract class TempFolder : IDisposable
{
    protected readonly string Root = Directory.CreateTempSubdirectory("dukou").FullName;
    protected DataFiles Files => new(Path.Combine(Root, "data"));
    protected string Exe(params string[] parts)
    {
        string file = Path.Combine([Root, .. parts]);
        Directory.CreateDirectory(Path.GetDirectoryName(file));
        File.WriteAllText(file, "");
        return file;
    }
    public void Dispose() { Directory.Delete(Root, true); GC.SuppressFinalize(this); }
}
