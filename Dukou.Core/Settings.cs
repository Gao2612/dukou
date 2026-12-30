using System.Text.Json;
using System.Text.Json.Serialization;
namespace Dukou;

public class Settings
{
    public string[] ExpectedRegions { get; set; } = ["SG", "JP", "HK", "TW", "US", "KR"];
    public string ActiveRegion { get; set; } = "SG";
    public string ProxyHost { get; set; } = "127.0.0.1";
    public int ProxyPort { get; set; } = 7897;
    /// <summary>暂停到几点（本地时间 Ticks）；0 表示没有暂停。</summary>
    public long PauseUntil { get; set; }
    public int IntervalSeconds { get; set; } = 30;
    public int LogMaxBytes { get; set; } = 256000;
    /// <summary>专用线路的本机端口；下一个端口给渡口自己核对出口用。默认避开 Clash Verge 自己用的 7895 到 7899。</summary>
    public int EntryPort { get; set; } = 17899;
    /// <summary>不认识的字段原样写回，新旧版本来回换时不丢配置。</summary>
    [JsonExtensionData] public Dictionary<string, JsonElement> Extra { get; set; }

    [JsonIgnore] public string ProxyAddress => ProxyHost + ":" + ProxyPort;
    [JsonIgnore] public string ActiveName => Regions.Name(ActiveRegion);
    [JsonIgnore] public bool Paused => PauseUntil > 0;

    /// <summary>逐项校验，非法的单项回到默认值，不牵连其他项。</summary>
    public static Settings Clean(Settings raw)
    {
        var s = new Settings();
        if (raw == null) return s;
        var regions = (raw.ExpectedRegions ?? []).Select(x => (x ?? "").Trim().ToUpperInvariant()).Where(Regions.IsCode).Distinct().ToArray();
        if (regions.Length > 0) s.ExpectedRegions = regions;
        string active = (raw.ActiveRegion ?? "").Trim().ToUpperInvariant();
        s.ActiveRegion = s.ExpectedRegions.Contains(active) ? active : s.ExpectedRegions.Contains(s.ActiveRegion) ? s.ActiveRegion : s.ExpectedRegions[0];
        if (!string.IsNullOrWhiteSpace(raw.ProxyHost)) s.ProxyHost = raw.ProxyHost.Trim();
        if (raw.ProxyPort is > 0 and < 65536) s.ProxyPort = raw.ProxyPort;
        if (raw.IntervalSeconds is >= 5 and <= 3600) s.IntervalSeconds = raw.IntervalSeconds;
        if (raw.LogMaxBytes >= 1024) s.LogMaxBytes = raw.LogMaxBytes;
        if (raw.EntryPort is > 1023 and < 65535) s.EntryPort = raw.EntryPort;
        if (raw.PauseUntil > 0 && raw.PauseUntil <= DateTime.MaxValue.Ticks) s.PauseUntil = raw.PauseUntil;
        s.Extra = raw.Extra;
        return s;
    }

    /// <summary>problem 不为 null 时说明文件读不出来，已留底并改用默认设置。</summary>
    public static Settings Load(DataFiles files, out string problem)
    {
        problem = null;
        if (!File.Exists(files.Settings)) return new Settings();
        try { return Clean(DataFiles.Parse<Settings>(File.ReadAllText(files.Settings))); }
        catch (Exception e)
        {
            string backup = DataFiles.SetAside(files.Settings);
            problem = "设置文件读不出来，先用默认设置" + (backup == null ? "" : "，原文件留底为 " + backup) + "（" + e.GetType().Name + "）";
            return new Settings();
        }
    }

    public void Save(DataFiles files) => DataFiles.WriteAtomic(files.Settings, DataFiles.Format(this));
}
