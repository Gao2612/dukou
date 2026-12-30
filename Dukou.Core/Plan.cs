using System.Security.Cryptography;
namespace Dukou;

/// <summary>
/// 交给提权进程一次办完的事。普通进程写成文件，路径和内容的 SHA-256 放在命令行里一起提权：
/// 用户在管理员窗口点「是」之后，别的程序再改这个文件也没用。
/// 不让提权进程自己去读 rules.json，因为用另一个管理员账号确认时，它看到的是那个账号的目录。
/// </summary>
public class Plan
{
    public class Entry { public string File { get; set; } public int Mode { get; set; } }

    /// <summary>先删掉全部渡口规则（暂停）。</summary>
    public bool Clear { get; set; }
    /// <summary>按规则名删除，用于解除限制和清理残留。</summary>
    public List<string> Remove { get; set; } = [];
    public List<Entry> Set { get; set; } = [];

    [System.Text.Json.Serialization.JsonIgnore] public bool Empty => !Clear && Remove.Count == 0 && Set.Count == 0;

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
    /// </summary>
    public int Run(object policy, Func<object> create)
    {
        if (Remove.Any(x => !AppPaths.IsKey(x))) return Codes.Refused;
        foreach (var e in Set) if (e?.File == null || e.Mode is < 1 or > 2 || !AppPaths.Allowed(e.File) || !File.Exists(e.File)) return Codes.Refused;
        if (Set.Count > 0 && Firewall.Read(policy).Off) return Codes.FirewallOff;
        int first = Codes.Done, failed = 0;
        void Note(int code) { if (code == Codes.Done) return; failed++; if (first == Codes.Done) first = code; }
        var remove = new List<string>(Remove);
        if (Clear) foreach (FirewallRule r in Firewall.Read(policy).Rules) if (!remove.Contains(r.Name)) remove.Add(r.Name);
        foreach (var key in remove) { try { Note(Firewall.Remove(policy, key)); } catch { Note(Codes.ClearFailed); } }
        foreach (var e in Set) { try { Note(Firewall.Write(policy, create, Path.GetFullPath(e.File), e.Mode)); } catch { Note(Codes.Error); } }
        return failed > 0 && failed < remove.Count + Set.Count ? Codes.Partial : first;
    }
}
