using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
namespace Dukou.Setup;

/// <summary>用户自己目录里的收尾，用普通权限做：删掉旧位置的程序文件，把指向它的快捷方式改到新位置。</summary>
static class Personal
{
    static string OldFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Dukou");
    /// <summary>0.4 及以前手动复制安装的位置；没有就是 null。</summary>
    public static string OldCopy => File.Exists(Path.Combine(OldFolder, "Dukou.exe")) ? OldFolder : null;

    static bool IsOurs(string file)
    {
        string name = Path.GetFileName(file);
        return new[] { "Dukou.exe", "Dukou.dll", "Dukou.pdb", "Dukou.deps.json", "Dukou.runtimeconfig.json", "Dukou.Core.dll", "Dukou.Core.pdb" }.Contains(name, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>还没有看守名单时，按现在的应用列表做一份；已经有名单就返回 null，更新程序不会动它。</summary>
    public static Plan WatchedApps(out string names)
    {
        names = "";
        if (WatchStore.Open()?.Read() != null) return null;
        var existing = (Firewall.Read().Rules ?? []).Where(x => !string.IsNullOrEmpty(x.Application)).ToArray();
        // 应用列表读不出来时，按防火墙里现有的规则找回，免得名单是空的却没人知道。
        var items = (RuleStore.Load(DataFiles.Default, () => existing, out _) ?? []).Where(x => x.Mode != 0 && !Expiry.Passed(x.ExpiresAt)).ToArray();
        long pause = Settings.Load(DataFiles.Default, out _).PauseUntil;
        var plan = new Plan { Clear = pause > 0, PauseUntil = pause };
        foreach (var item in items)
            foreach (var file in AppPaths.Family(item.File, existing.Select(x => x.Application)).Where(x => File.Exists(x) && AppPaths.Allowed(x)))
                if (!plan.Set.Any(x => AppPaths.Same(x.File, file))) plan.Set.Add(new() { File = file, Mode = item.Mode, ExpiresAt = item.ExpiresAt });
        names = string.Join("\n", items.Take(8).Select(x => "  " + x.Name + "：" + x.ModeName)) + (items.Length > 8 ? "\n  ……共 " + items.Length + " 个" : "");
        return plan;
    }

    /// <summary>返回旧文件夹里没有动的、不是渡口的文件。</summary>
    public static string[] MoveToNewCopy()
    {
        string old = OldCopy;
        if (old == null) return [];
        string exe = Path.Combine(old, "Dukou.exe");
        foreach (var link in Links()) try { Shortcuts.Retarget(link, exe, Machine.App); } catch { }
        foreach (var file in Directory.GetFiles(old).Where(IsOurs)) try { File.Delete(file); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        var left = Directory.GetFileSystemEntries(old);
        if (left.Length == 0) try { Directory.Delete(old); } catch (IOException) { }
        return left;
    }

    static IEnumerable<string> Links()
    {
        string pinned = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");
        var folders = new[] { Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.Programs), pinned };
        // 「启动」文件夹在 Programs 里面，会一起找到。
        return folders.Where(Directory.Exists).SelectMany(x => Directory.EnumerateFiles(x, "*.lnk", new EnumerationOptions { RecurseSubdirectories = x != folders[0], IgnoreInaccessible = true })).ToArray();
    }
}

/// <summary>读写快捷方式。不用 WScript.Shell：它不认系统语言以外的文字，非中文 Windows 上连「渡口.lnk」都存不了。</summary>
static class Shortcuts
{
    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellLink
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int size, IntPtr find, uint flags);
        void GetIDList(out IntPtr id);
        void SetIDList(IntPtr id);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder text, int size);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string text);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder folder, int size);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string folder);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder arguments, int size);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string arguments);
        void GetHotkey(out short key);
        void SetHotkey(short key);
        void GetShowCmd(out int show);
        void SetShowCmd(int show);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int size, out int index);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string file, int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
        void Resolve(IntPtr window, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }

    static IShellLink New() => (IShellLink)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046"), true));

    static void Point(IShellLink link, string target)
    {
        link.SetPath(target);
        link.SetWorkingDirectory(Path.GetDirectoryName(target));
        link.SetIconLocation(target, 0);
    }

    public static void Create(string file, string target, string description)
    {
        var link = New();
        Point(link, target);
        link.SetDescription(description);
        ((IPersistFile)link).Save(file, true);
    }

    public static void Retarget(string file, string from, string to)
    {
        const int ReadWrite = 2, RawPath = 4;
        var link = New();
        ((IPersistFile)link).Load(file, ReadWrite);
        var target = new StringBuilder(1024);
        link.GetPath(target, target.Capacity, IntPtr.Zero, RawPath);
        if (!AppPaths.Same(Environment.ExpandEnvironmentVariables(target.ToString()), from)) return;
        Point(link, to);
        ((IPersistFile)link).Save(file, true);
    }
}
