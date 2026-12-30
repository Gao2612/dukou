using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
namespace Dukou;

/// <summary>哪些程序能管、规则叫什么名字、同一个应用有哪些实际路径。</summary>
public static partial class AppPaths
{
    static readonly HashSet<string> Refused = new(StringComparer.OrdinalIgnoreCase)
    {
        "dukou", "mihomo", "verge-mihomo", "clash-verge", "clash-verge-service", "powershell", "pwsh", "cmd", "rundll32", "explorer",
        "wscript", "cscript", "mshta", "svchost", "services", "lsass", "wininit", "winlogon", "csrss",
    };

    // 只在添加时拦：限制代理内核等于让全机断网。已经写过规则的不受影响，仍能解除。
    static readonly HashSet<string> ProxyCores = new(StringComparer.OrdinalIgnoreCase)
    {
        "clash", "clash-meta", "clash-win64", "mihomo-party", "sparkle", "flclash", "flclashcore", "sing-box", "xray", "v2ray", "v2rayn", "nekoray", "nekobox", "nekobox_core", "hiddify", "hiddifycli",
    };

    static readonly HashSet<string> Launchers = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "msedge", "firefox", "brave", "opera", "msedge_proxy", "chrome_proxy", "update", "java", "javaw", "python", "pythonw", "node", "dotnet", "steam", "launcher",
    };

    public static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>提权进程和界面共用的底线：本机盘符下的 EXE，不在 Windows 目录，不是系统组件、终端或渡口自己。</summary>
    public static bool Allowed(string file) =>
        !string.IsNullOrEmpty(file) && Path.IsPathFullyQualified(file) && !file.StartsWith(@"\\") && file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
        && !InWindowsFolder(file) && !Refused.Contains(Path.GetFileNameWithoutExtension(file));

    static bool InWindowsFolder(string file)
    {
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return windows != "" && file.StartsWith(windows + @"\", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsProxyCore(string file) => ProxyCores.Contains(Path.GetFileNameWithoutExtension(file));

    /// <summary>规则名由路径算出，改算法会让已有规则全部变成残留。</summary>
    public static string Key(string file) => "Dukou-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(file).ToUpperInvariant())))[..24];

    [GeneratedRegex("^Dukou-[0-9A-F]{24}$")] private static partial Regex KeyPattern();
    public static bool IsKey(string name) => name != null && KeyPattern().IsMatch(name);

    /// <summary>把用户选的 EXE 或快捷方式变成真实程序路径，不合适的抛出带说明的异常。</summary>
    public static string Resolve(string file)
    {
        if (file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) file = ShortcutTarget(file);
        if (!Allowed(file) || !File.Exists(file)) throw new InvalidOperationException("需要本机 EXE 或指向它的快捷方式。系统组件、网页和代理核心不可选。");
        if (IsProxyCore(file)) throw new InvalidOperationException("这是代理程序。限制它会让所有走代理的应用都断网，所以不能选。");
        return Path.GetFullPath(file);
    }

    static string ShortcutTarget(string file)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
        dynamic link = shell.CreateShortcut(file);
        string target = Environment.ExpandEnvironmentVariables((string)link.TargetPath), arguments = (string)link.Arguments ?? "";
        // Squirrel 安装的应用（Discord、旧版 Claude 等）的快捷方式指向 Update.exe --processStart 真实程序.exe。
        if (SquirrelStart(target, arguments) is { } started) return started;
        if (!string.IsNullOrWhiteSpace(arguments) && (Launchers.Contains(Path.GetFileNameWithoutExtension(target)) || arguments.Contains("://")))
            throw new InvalidOperationException("此快捷方式通过浏览器或通用启动器打开。请从运行中选择真实程序。");
        return target;
    }

    [GeneratedRegex("--processStart[ =]+(?:\"([^\"\\\\/]+\\.exe)\"|([^\"\\\\/\\s]+\\.exe))", RegexOptions.IgnoreCase)] private static partial Regex ProcessStart();

    public static string SquirrelStart(string target, string arguments)
    {
        if (!Path.GetFileName(target).Equals("Update.exe", StringComparison.OrdinalIgnoreCase)) return null;
        var m = ProcessStart().Match(arguments ?? "");
        if (!m.Success) return null;
        string name = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
        return Family(Path.Combine(Path.GetDirectoryName(target), name)).FirstOrDefault(File.Exists);
    }

    [GeneratedRegex(@"^app-\d+(\.\d+)+", RegexOptions.IgnoreCase)] private static partial Regex VersionFolder();

    /// <summary>
    /// 一个应用实际会用到的全部程序路径。
    /// Squirrel 安装的应用，根目录下的 EXE 只是启动壳，真正联网的是 app-版本号 目录里的同名 EXE，每次更新换一个目录；
    /// 商店应用装在带版本号的包目录里，更新后路径也会变。只给用户选的那一个路径写规则，等于没管住。
    /// running 是当前运行中的程序路径，用来补上查不到安装信息的情况。
    /// </summary>
    public static string[] Family(string file, IEnumerable<string> running = null)
    {
        var found = new List<string> { file };
        void Add(string path) { if (!found.Any(x => Same(x, path))) found.Add(path); }
        string folder = Path.GetDirectoryName(file), name = Path.GetFileName(file), root = Root(file);
        try
        {
            if (File.Exists(Path.Combine(root, name)) && !Same(root, folder)) Add(Path.Combine(root, name));
            if (Directory.Exists(root))
                foreach (var sub in Directory.EnumerateDirectories(root, "app-*").Order(StringComparer.OrdinalIgnoreCase))
                    if (VersionFolder().IsMatch(Path.GetFileName(sub)) && File.Exists(Path.Combine(sub, name))) Add(Path.Combine(sub, name));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        if (Package(file) is { } package)
            foreach (var installed in StorePackages.Folders())
                if (Package(Path.Combine(installed, "x")) is { } other && Same(other.Id, package.Id)) Add(Path.Combine(installed, package.Inside));
        foreach (var path in running ?? []) if (SameApp(file, path)) Add(path);
        return [.. found];
    }

    static string Root(string file)
    {
        string folder = Path.GetDirectoryName(file) ?? "";
        return VersionFolder().IsMatch(Path.GetFileName(folder)) ? Path.GetDirectoryName(folder) : folder;
    }

    /// <summary>两个路径是不是同一个应用的不同版本。</summary>
    public static bool SameApp(string a, string b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
        if (Same(a, b)) return true;
        if (Package(a) is { } x && Package(b) is { } y) return Same(x.Id, y.Id) && Same(x.Inside, y.Inside);
        bool versioned = VersionFolder().IsMatch(Path.GetFileName(Path.GetDirectoryName(a) ?? "")) || VersionFolder().IsMatch(Path.GetFileName(Path.GetDirectoryName(b) ?? ""));
        return versioned && Same(Path.GetFileName(a), Path.GetFileName(b)) && Same(Root(a), Root(b));
    }

    // 包目录名：名称_版本_架构_资源_发布者。除版本外都相同才算同一个应用。
    [GeneratedRegex(@"[\\/]WindowsApps[\\/]([^\\/_]+)_[\d.]+_([^\\/_]*)_([^\\/_]*)_([^\\/_]+)[\\/](.+)$", RegexOptions.IgnoreCase)] private static partial Regex PackagePath();

    public static (string Id, string Inside)? Package(string file)
    {
        var m = PackagePath().Match(file ?? "");
        return m.Success ? (string.Join('_', m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value, m.Groups[4].Value), m.Groups[5].Value) : null;
    }
}

/// <summary>当前用户装的商店应用。WindowsApps 目录普通用户列不出来，安装位置从注册表读。</summary>
static class StorePackages
{
    public static IEnumerable<string> Folders()
    {
        if (!OperatingSystem.IsWindows()) return [];
        try
        {
            using var root = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages");
            var folders = new List<string>();
            foreach (var name in root?.GetSubKeyNames() ?? [])
            {
                using var key = root.OpenSubKey(name);
                if (key?.GetValue("PackageRootFolder") is string folder && folder != "") folders.Add(folder);
            }
            return folders;
        }
        catch { return []; }
    }
}
