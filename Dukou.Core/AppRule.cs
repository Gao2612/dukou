using System.Text.Json.Serialization;
namespace Dukou;

/// <summary>用户给一个应用定的规则。rules.json 就是它的列表，字段名不能改。</summary>
public class AppRule
{
    public string File { get; set; }
    /// <summary>0 跟随系统，1 限制直连，2 阻止出站。</summary>
    public int Mode { get; set; }
    public bool ExitOnFault { get; set; }
    /// <summary>见 <see cref="Expiry"/>。</summary>
    public long ExpiresAt { get; set; }
    /// <summary>走专用线路。只在「限制直连」时有意义：不挡住直连，它就能绕开线路。</summary>
    public bool UseEntry { get; set; }
    [JsonExtensionData] public Dictionary<string, System.Text.Json.JsonElement> Extra { get; set; }

    [JsonIgnore] public string Name => ProgramNames.Of(File);
    [JsonIgnore] public string ModeName => NameOf(Mode);
    public static string NameOf(int mode) => mode switch { 1 => "限制直连", 2 => "阻止出站", _ => "跟随系统" };
}

/// <summary>给人看的程序名：优先用程序自带的说明（如「Google Chrome」），没有就用文件名。</summary>
public static class ProgramNames
{
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static string Of(string file) => Cache.GetOrAdd(file, path =>
    {
        string plain = Path.GetFileNameWithoutExtension(path), told = "";
        try { told = System.Diagnostics.FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim() ?? ""; } catch { }
        return Pick(plain, told);
    });

    // 说明太长或是打包工具的默认值时，反而不如文件名好认。
    public static string Pick(string plain, string told) => told.Length is 0 or > 28 || told.Equals("Electron", StringComparison.OrdinalIgnoreCase) || told.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? plain : told;
}

/// <summary>有效期：0 永久；正数是到期时刻（本地时间 Ticks）；负数是「本次开机内有效」，绝对值为写入时的开机时刻。</summary>
public static class Expiry
{
    // 只在启动时算一次：每次重算都会差几毫秒到几秒，而本进程运行期间不可能跨过重启。
    // .NET 11 起 TickCount64 不再计入睡眠时间，升级目标框架前要先换掉它。
    public static readonly long Boot = DateTime.Now.Ticks - Environment.TickCount64 * TimeSpan.TicksPerMillisecond;

    public static bool SameBoot(long saved, long boot) => Math.Abs(boot - saved) <= TimeSpan.TicksPerMinute;
    public static bool Passed(long at) => Passed(at, DateTime.Now.Ticks, Boot);
    public static bool Passed(long at, long now, long boot) => at != 0 && (at > 0 ? now >= at : !SameBoot(-at, boot));

    /// <summary>界面下拉框的四项：永久、30 分钟、60 分钟、本次开机。</summary>
    public static long FromChoice(int index) => index switch
    {
        1 => DateTime.Now.AddMinutes(30).Ticks,
        2 => DateTime.Now.AddMinutes(60).Ticks,
        3 => -Boot,
        _ => 0,
    };

    public static int ToChoice(long at) => at == 0 ? 0 : at < 0 ? 3 : at - DateTime.Now.Ticks <= TimeSpan.FromMinutes(30).Ticks ? 1 : 2;

    public static string Text(long at)
    {
        if (at == 0) return "永久生效";
        if (at < 0) return "本次开机内有效，重启后恢复";
        var left = TimeSpan.FromTicks(at - DateTime.Now.Ticks);
        string rest = left <= TimeSpan.Zero ? "已到期" : left.TotalMinutes >= 1 ? (int)left.TotalMinutes + " 分钟后恢复" : (int)left.TotalSeconds + " 秒后恢复";
        return "至 " + new DateTime(at).ToString("HH:mm") + "（" + rest + "）";
    }
}

public static class RuleStore
{
    /// <summary>
    /// 返回 null 表示文件不存在（第一次运行）。文件损坏时留底，并按防火墙里现有的渡口规则重建列表，
    /// 这样限制还在的应用不会从界面上消失。有效期无法还原，一律按永久处理。
    /// </summary>
    public static List<AppRule> Load(DataFiles files, Func<IEnumerable<FirewallRule>> existing, out string problem)
    {
        problem = null;
        if (!File.Exists(files.Rules)) return null;
        try { return Clean(DataFiles.Parse<List<AppRule>>(File.ReadAllText(files.Rules))); }
        catch (Exception e)
        {
            string backup = DataFiles.SetAside(files.Rules);
            var rebuilt = Clean((existing?.Invoke() ?? []).Where(r => !string.IsNullOrEmpty(r.Application)).Select(r => new AppRule { File = r.Application, Mode = r.Remote == "*" ? 2 : 1 }));
            problem = "应用列表读不出来" + (backup == null ? "" : "，原文件留底为 " + backup) + "。已按防火墙里的规则找回 " + rebuilt.Count + " 个应用，请核对（" + e.GetType().Name + "）";
            return rebuilt;
        }
    }

    /// <summary>去掉没有路径的条目，合并同一路径的重复条目（保留有限制的那条）。</summary>
    public static List<AppRule> Clean(IEnumerable<AppRule> raw)
    {
        var list = new List<AppRule>();
        foreach (var item in raw ?? [])
        {
            if (string.IsNullOrWhiteSpace(item?.File)) continue;
            if (item.Mode is < 0 or > 2) item.Mode = 0;
            if (item.Mode != 1) item.ExitOnFault = item.UseEntry = false;
            if (item.Mode == 0) item.ExpiresAt = 0;
            int same = list.FindIndex(x => AppPaths.Same(x.File, item.File));
            if (same < 0) list.Add(item);
            else if (list[same].Mode == 0 && item.Mode != 0) list[same] = item;
        }
        return list;
    }

    public static void Save(DataFiles files, IEnumerable<AppRule> items) => DataFiles.WriteAtomic(files.Rules, DataFiles.Format(items.ToArray()));
}
