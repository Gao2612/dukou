using System.Security.Cryptography;
namespace Dukou;

/// <summary>
/// 交给提权进程一次办完的事。普通进程写成文件，路径和内容的 SHA-256 放在命令行里一起提权：
/// 用户在管理员窗口点「是」之后，别的程序再改这个文件也没用。
/// 不让提权进程自己去读 rules.json，因为用另一个管理员账号确认时，它看到的是那个账号的目录。
/// </summary>
public class Plan
{
    public class Entry { public string File { get; set; } public int Mode { get; set; } /* 见 Expiry，给看守用。 */ public long ExpiresAt { get; set; } }

    /// <summary>先删掉全部渡口规则（暂停）。</summary>
    public bool Clear { get; set; }
    /// <summary>和 Clear 一起用：暂停到几点（本地时间 Ticks）；0 是一直暂停到有人恢复。</summary>
    public long PauseUntil { get; set; }
    /// <summary>结束暂停。</summary>
    public bool Resume { get; set; }
    /// <summary>按规则名删除，用于解除限制和清理残留。</summary>
    public List<string> Remove { get; set; } = [];
    public List<Entry> Set { get; set; } = [];

    [System.Text.Json.Serialization.JsonIgnore] public bool Empty => !Clear && !Resume && Remove.Count == 0 && Set.Count == 0;

    public const int MaxBytes = 1 << 20;

    /// <summary>写成文件，返回提权进程的命令行参数。</summary>
    public string[] Write(string folder)
    {
        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, "plan-" + Guid.NewGuid().ToString("N") + ".json");
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes(DataFiles.Format(this));
        File.WriteAllBytes(file, bytes);
        return ["--plan", file, Convert.ToHexString(SHA256.HashData(bytes))];
    }

    /// <summary>只读一次，核对过的就是要执行的。内容不符或格式不对时返回 null。</summary>
    public static Plan Read(string file, string hash)
    {
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > MaxBytes) return null;
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            if (!string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), hash, StringComparison.OrdinalIgnoreCase)) return null;
            var plan = DataFiles.Parse<Plan>(System.Text.Encoding.UTF8.GetString(bytes));
            return plan?.Remove == null || plan.Set == null ? null : plan;
        }
        catch { return null; }
    }

    /// <summary>
    /// 在提权进程里执行。先把每一项都检查一遍，有不合规的就一条都不动；动手以后某条失败仍继续其余的，
    /// 最后返回第一个错误，多条中只有部分失败时返回 Partial。
    /// 装了看守时，名单先改成操作之后的样子再动防火墙，没全部成功就改回去：否则看守会把刚删的规则补回来。
    /// </summary>
    public int Run(object policy, Func<object> create, IWatchStore watch = null)
    {
        if (watch == null) return Carry(policy, create, false);
        IDisposable hold;
        try { hold = watch.Lock(); } catch (TimeoutException) { return Codes.Busy; }
        using (hold)
        {
            var before = watch.Read();
            if (before == null || !Valid()) return Carry(policy, create, false);
            // 重启后看守还没来得及跑：先把「本次开机内有效」的清掉，不然写名单时会被当成这次开机新加的。
            if (before.UsesBoot && watch.Rebooted) { Keeper.Step(policy, create, watch, DateTime.UtcNow); before = watch.Read(); }
            var after = before.With(this);
            watch.Write(after);
            int code = Codes.Error;
            try { return code = Carry(policy, create, after.Paused); }
            finally { if (code != Codes.Done) watch.Write(before); }
        }
    }

    /// <summary>每一项都合规才动手。</summary>
    public bool Valid() => Remove.All(AppPaths.IsKey) && Set.All(e => e?.File != null && e.Mode is 1 or 2 && AppPaths.Allowed(e.File) && File.Exists(e.File));

    /// <summary>paused：暂停中的改动只记进名单，恢复时才写规则。</summary>
    int Carry(object policy, Func<object> create, bool paused)
    {
        if (!Valid()) return Codes.Refused;
        var write = paused ? [] : Set;
        if (write.Count > 0 && Firewall.Read(policy).Off) return Codes.FirewallOff;
        int first = Codes.Done, failed = 0;
        void Note(int code) { if (code == Codes.Done) return; failed++; if (first == Codes.Done) first = code; }
        var remove = new List<string>(Remove);
        if (Clear) foreach (FirewallRule r in Firewall.Read(policy).Rules) if (!remove.Contains(r.Name)) remove.Add(r.Name);
        foreach (var key in remove) { try { Note(Firewall.Remove(policy, key)); } catch { Note(Codes.ClearFailed); } }
        foreach (var e in write) { try { Note(Firewall.Write(policy, create, Path.GetFullPath(e.File), e.Mode)); } catch { Note(Codes.Error); } }
        return failed > 0 && failed < remove.Count + write.Count ? Codes.Partial : first;
    }
}
