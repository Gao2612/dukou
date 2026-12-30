using System.Text.Json.Serialization;
namespace Dukou;

/// <summary>
/// 看守照着补规则的名单。放在只有管理员能改的地方，只在用户点过管理员窗口的操作里更新。
/// 时间都是 UTC Ticks，换时区不受影响。
/// </summary>
public class WatchList
{
    public const long UntilResumed = -1, ThisBoot = -1;

    public class Entry
    {
        public string File { get; set; }
        public int Mode { get; set; }
        /// <summary>0 永久；正数是到期时刻；<see cref="ThisBoot"/> 是重启后解除。</summary>
        public long ExpiresAt { get; set; }
    }

    /// <summary>0 没有暂停；正数是暂停到几点；<see cref="UntilResumed"/> 是一直暂停到有人恢复。</summary>
    public long PauseUntil { get; set; }
    public List<Entry> Rules { get; set; } = [];

    [JsonIgnore] public bool Paused => PauseUntil != 0;
    [JsonIgnore] public bool UsesBoot => Rules.Any(x => x.ExpiresAt == ThisBoot);

    static long Utc(long local) => local <= 0 ? local : new DateTime(local, DateTimeKind.Local).ToUniversalTime().Ticks;

    /// <summary>这份名单加上一次操作以后的样子。原来的不动，操作失败时还要写回去。</summary>
    public WatchList With(Plan plan)
    {
        var next = new WatchList { PauseUntil = plan.Clear ? plan.PauseUntil > 0 ? Utc(plan.PauseUntil) : UntilResumed : plan.Resume ? 0 : PauseUntil };
        next.Rules.AddRange(Rules.Where(x => !plan.Remove.Contains(AppPaths.Key(x.File)) && !plan.Set.Any(s => AppPaths.Same(s.File, x.File))));
        next.Rules.AddRange(plan.Set.Select(x => new Entry { File = Path.GetFullPath(x.File), Mode = x.Mode, ExpiresAt = x.ExpiresAt < 0 ? ThisBoot : Utc(x.ExpiresAt) }));
        return next;
    }
}

/// <summary>看守每次跑完留下的记录，给界面看。</summary>
public class WatchStatus
{
    public record Event(long At, string File, string What);

    public long LastRun { get; set; }
    /// <summary>见 <see cref="Codes"/>；0 是一切正常。</summary>
    public int Problem { get; set; }
    /// <summary>最近做过的事，新的在前。</summary>
    public List<Event> Events { get; set; } = [];

    public const string Refilled = "规则不见了或被改过，已补回", Resumed = "暂停到点，已恢复限制", Expired = "临时规则到期，已解除限制";
    const int Keep = 30;
    public void Note(DateTime utc, string file, string what) { Events.Insert(0, new(utc.Ticks, file, what)); if (Events.Count > Keep) Events.RemoveRange(Keep, Events.Count - Keep); }
}

/// <summary>界面读到的看守情况。</summary>
public record WatchState(WatchList List, WatchStatus Status)
{
    /// <summary>每分钟至少跑一次；5 分钟没动静就当它停了。</summary>
    public bool Fresh(DateTime utc) => utc.Ticks - Status.LastRun is var age && age < TimeSpan.FromMinutes(5).Ticks && age > -TimeSpan.FromMinutes(5).Ticks;
    public IEnumerable<WatchList.Entry> For(AppRule item) => List.Rules.Where(x => AppPaths.SameApp(item.File, x.File));
}

/// <summary>名单和记录存在哪。真的在注册表里，测试用内存里的。</summary>
public interface IWatchStore
{
    /// <summary>名单和防火墙要一起改，同一时刻只能有一个进程在改。等不到时抛 <see cref="TimeoutException"/>。</summary>
    IDisposable Lock();
    /// <summary>返回 null 表示没有装看守。</summary>
    WatchList Read();
    void Write(WatchList list);
    WatchStatus ReadStatus();
    void WriteStatus(WatchStatus status);
    /// <summary>上次写入「本次开机内有效」以后有没有重启过。</summary>
    bool Rebooted { get; }
}

/// <summary>
/// 看守跑一次要做的事：到点的暂停恢复，到期的临时规则解除，少了或被改过的规则补回。
/// 只碰名单里的规则，不认识的 Dukou-* 规则不删；防火墙整个被关掉时只记下来，不去打开。
/// </summary>
public static class Keeper
{
    /// <summary>返回这次动了几条规则；没有名单时返回 -1。</summary>
    public static int Run(object policy, Func<object> create, IWatchStore store, DateTime utc)
    {
        using var hold = store.Lock();
        return Step(policy, create, store, utc);
    }

    /// <summary>同上，调用的人已经拿着锁。</summary>
    internal static int Step(object policy, Func<object> create, IWatchStore store, DateTime utc)
    {
        var list = store.Read();
        if (list == null) return -1;
        var status = store.ReadStatus() ?? new();
        int touched = 0, problem = Codes.Done;
        bool resumed = list.PauseUntil > 0 && utc.Ticks >= list.PauseUntil, rebooted = list.UsesBoot && store.Rebooted;
        if (resumed) { list.PauseUntil = 0; store.Write(list); }
        foreach (var entry in list.Rules.Where(x => x.ExpiresAt > 0 ? utc.Ticks >= x.ExpiresAt : x.ExpiresAt == WatchList.ThisBoot && rebooted).ToArray())
        {
            // 先从名单里拿掉再删规则：反过来中途停下的话，下次又会补回去。
            list.Rules.Remove(entry);
            store.Write(list);
            int code = Firewall.Remove(policy, AppPaths.Key(entry.File));
            if (code != Codes.Done) problem = code;
            status.Note(utc, entry.File, WatchStatus.Expired);
            touched++;
        }
        if (!list.Paused && list.Rules.Count > 0)
        {
            if (Firewall.IsOff(policy)) problem = Codes.FirewallOff;
            else foreach (var entry in list.Rules)
            {
                if (Firewall.Holds(policy, entry.File, entry.Mode)) continue;
                int code;
                try { code = AppPaths.Allowed(entry.File) && entry.Mode is 1 or 2 ? Firewall.Write(policy, create, entry.File, entry.Mode) : Codes.Refused; }
                catch { code = Codes.Error; }
                if (code != Codes.Done) { problem = code; continue; }
                status.Note(utc, entry.File, resumed ? WatchStatus.Resumed : WatchStatus.Refilled);
                touched++;
            }
        }
        status.LastRun = utc.Ticks;
        status.Problem = problem;
        store.WriteStatus(status);
        return touched;
    }
}
