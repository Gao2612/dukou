namespace Dukou;

public enum LogLevel { Info, Good, Warning }

public record LogLine(string Time, string Text, LogLevel Level)
{
    static readonly string[] Bad = ["未能", "无法", "失败", "异常", "出错", "无结果", "不见了", "已断开", "读不出来", "无效", "没管到", "看守停了"];
    static readonly string[] Fine = ["已恢复", "已撤销", "已接通", "限制直连", "阻止出站", "已启动", "已请求启动"];

    /// <summary>日志一行是「时间    内容」。旧版本写的、没有按这个格式的行也照样显示。</summary>
    public static LogLine Parse(string line)
    {
        int cut = line.IndexOf("    ", StringComparison.Ordinal);
        string time = cut > 0 ? line[..cut] : "", text = cut > 0 ? line[(cut + 4)..].Trim() : line.Trim();
        return new(time, text, Bad.Any(text.Contains) ? LogLevel.Warning : Fine.Any(text.Contains) ? LogLevel.Good : LogLevel.Info);
    }

    public static LogLine[] Filter(IEnumerable<LogLine> lines, string words, bool warningsOnly)
    {
        var parts = (words ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return lines.Where(l => (!warningsOnly || l.Level == LogLevel.Warning) && parts.All(p => (l.Time + " " + l.Text).Contains(p, StringComparison.OrdinalIgnoreCase))).ToArray();
    }
}

/// <summary>activity.log 的读写。只记时间、状态和错误类型。写不进去不影响主流程。</summary>
public sealed class ActivityLog(DataFiles files, Func<int> maxBytes)
{
    readonly Lock gate = new();
    public event Action Changed;

    public void Add(string text)
    {
        lock (gate)
        {
            try
            {
                Directory.CreateDirectory(files.Root);
                if (File.Exists(files.Log) && new FileInfo(files.Log).Length > maxBytes()) File.Move(files.Log, files.Log + ".old", true);
                File.AppendAllText(files.Log, DateTime.Now.ToString("MM-dd HH:mm:ss") + "    " + text.ReplaceLineEndings(" ") + Environment.NewLine);
            }
            catch { }
        }
        Changed?.Invoke();
    }

    /// <summary>最近的若干行，新的在前。</summary>
    public LogLine[] Recent(int count = 300)
    {
        lock (gate)
        {
            try { return File.Exists(files.Log) ? File.ReadLines(files.Log).TakeLast(count).Reverse().Where(x => x.Trim() != "").Select(LogLine.Parse).ToArray() : []; }
            catch { return []; }
        }
    }
}
