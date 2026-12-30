using System.Text.Encodings.Web;
using System.Text.Json;
namespace Dukou;

/// <summary>数据目录里各文件的位置，以及统一的读写方式。</summary>
public sealed class DataFiles(string root)
{
    public static DataFiles Default { get; } = new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Dukou"));

    public string Root { get; } = root;
    public string Rules => Path.Combine(Root, "rules.json");
    public string Settings => Path.Combine(Root, "settings.json");
    public string Log => Path.Combine(Root, "activity.log");
    public string ClaudePath => Path.Combine(Root, "claude-path.txt");

    static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNameCaseInsensitive = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static T Parse<T>(string json) => JsonSerializer.Deserialize<T>(json, Options);
    public static string Format<T>(T value) => JsonSerializer.Serialize(value, Options);

    /// <summary>先写临时文件再替换，断电或中途退出时不会留下半个文件。被杀毒或同步软件短暂占用时重试几次，仍不行就抛出。</summary>
    public static void WriteAtomic(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string temp = path + ".tmp";
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                File.WriteAllText(temp, text);
                File.Move(temp, path, true);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < 4)
            {
                Thread.Sleep(60 * attempt);
            }
        }
    }

    /// <summary>读坏的文件改名留底，返回留底的文件名；留底失败返回 null。</summary>
    public static string SetAside(string path)
    {
        try
        {
            string backup = path + ".bad-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
            File.Copy(path, backup, true);
            return Path.GetFileName(backup);
        }
        catch { return null; }
    }
}
