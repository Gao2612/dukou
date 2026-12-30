using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;
namespace Dukou.Setup;

/// <summary>
/// 需要管理员权限的部分：Program Files、开始菜单、「已安装的应用」登记。
/// 这里不读也不写用户自己的目录：那些位置别的程序能动手脚，借管理员的手会改到不该改的地方。
/// </summary>
static class Machine
{
    const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Dukou";

    public static string ProgramFiles => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    public static string Folder => Path.Combine(ProgramFiles, "Dukou");
    public static string App => Path.Combine(Folder, "Dukou.exe");
    static string Shortcut => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "渡口.lnk");
    public static string Version => Assembly.GetExecutingAssembly().GetName().Version.ToString(3);
    public static bool HasPayload => Assembly.GetExecutingAssembly().GetManifestResourceInfo("payload.zip") != null;

    public static string ErrorLog => Path.Combine(ProgramFiles, "Dukou-安装出错.txt");

    /// <summary>提权的这一半没有界面，出错的原因写在旁边，成功后删掉。</summary>
    public static int Logged(Func<int> work)
    {
        try { int code = work(); if (code == Codes.Done) File.Delete(ErrorLog); return code; }
        catch (Exception e) { try { File.WriteAllText(ErrorLog, DateTime.Now + "\r\n" + e); } catch { } return Codes.Error; }
    }

    static bool IsAdministrator
    {
        get { using var me = WindowsIdentity.GetCurrent(); return new WindowsPrincipal(me).IsInRole(WindowsBuiltInRole.Administrator); }
    }

    /// <summary>先完整解到旁边，再用改名换上去：中途失败时，原来的那份原样还在。</summary>
    /// <param name="args">第一次装看守时带上名单：计划文件和它的 SHA-256。</param>
    public static int Install(string[] args)
    {
        if (!IsAdministrator) return SetupCodes.NotAdministrator;
        var list = new WatchList();
        if (args.Length == 2)
        {
            if (Plan.Read(args[0], args[1]) is not { } plan || !plan.Valid()) return Codes.PlanChanged;
            list = list.With(plan);
        }
        // 看守正在跑时文件换不掉，先停下；没装成就让原来的接着跑。
        WatchTask.Unregister();
        try { return Replace(list); }
        finally { if (WatchStore.Open() != null && File.Exists(WatchTask.Program)) WatchTask.Register(); }
    }

    static int Replace(WatchList first)
    {
        string fresh = Folder + ".new", old = Folder + ".old";
        // 上次换到一半断电：旧的那份改了名，新的还没换上。
        if (!Directory.Exists(Folder) && Directory.Exists(old)) Directory.Move(old, Folder);
        Delete(fresh);
        Delete(old);
        using (var payload = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip"))
        {
            if (payload == null) return SetupCodes.NoPayload;
            using var zip = new ZipArchive(payload);
            Protect(Directory.CreateDirectory(fresh));
            zip.ExtractToDirectory(fresh);
            foreach (var entry in new DirectoryInfo(fresh).EnumerateFileSystemInfos("*", SearchOption.AllDirectories)) Own(entry);
        }
        bool replacing = Directory.Exists(Folder);
        try { if (replacing) Directory.Move(Folder, old); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Delete(fresh); return SetupCodes.InUse; }
        try
        {
            Directory.Move(fresh, Folder);
            Register();
            var store = WatchStore.Create();
            using (store.Lock()) if (store.Read() == null) store.Write(first);
        }
        catch
        {
            Delete(Folder);
            if (replacing) Directory.Move(old, Folder);
            throw;
        }
        try { Delete(old); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return Codes.Done;
    }

    static readonly SecurityIdentifier Administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);

    /// <summary>
    /// 只有系统和管理员能改，其他人只能读和运行。不沿用 Program Files 的默认权限：
    /// 默认会给「创建者」完全控制，而创建者就是平时登录的这个用户，他的普通程序也就能改了。
    /// </summary>
    static void Protect(DirectoryInfo folder)
    {
        var security = new DirectorySecurity();
        security.SetSecurityDescriptorSddlForm("O:BAG:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;0x1200a9;;;BU)(A;OICI;0x1200a9;;;AC)");
        folder.SetAccessControl(security);
    }

    /// <summary>所有者永远能改权限，所以每个文件的所有者也要是管理员组。</summary>
    static void Own(FileSystemInfo entry)
    {
        if (entry is DirectoryInfo folder) { var s = folder.GetAccessControl(); s.SetOwner(Administrators); folder.SetAccessControl(s); }
        else if (entry is FileInfo file) { var s = file.GetAccessControl(); s.SetOwner(Administrators); file.SetAccessControl(s); }
    }

    static void Register()
    {
        Shortcuts.Create(Shortcut, App, "给指定应用加一层网络限制");
        using var key = Registry.LocalMachine.CreateSubKey(UninstallKey);
        string setup = Path.Combine(Folder, "Dukou.Setup.exe");
        key.SetValue("DisplayName", "渡口");
        key.SetValue("DisplayVersion", Version);
        key.SetValue("DisplayIcon", App);
        key.SetValue("Publisher", "Gao2612");
        key.SetValue("InstallLocation", Folder);
        key.SetValue("UninstallString", "\"" + setup + "\" --uninstall");
        key.SetValue("NoModify", 1);
        key.SetValue("NoRepair", 1);
        key.SetValue("EstimatedSize", (int)(new DirectoryInfo(Folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(x => x.Length) / 1024));
    }

    public static int Uninstall(bool clearRules)
    {
        if (!IsAdministrator) return SetupCodes.NotAdministrator;
        WatchTask.Unregister();
        WatchStore.Delete();
        if (clearRules)
        {
            var policy = Firewall.Policy();
            foreach (var name in Firewall.Read(policy).Rules.Select(x => x.Name).Where(AppPaths.IsKey).Distinct().ToArray())
                if (Firewall.Remove(policy, name) != Codes.Done) return Codes.ClearFailed;
        }
        File.Delete(Shortcut);
        Registry.LocalMachine.DeleteSubKeyTree(UninstallKey, false);
        return RemoveFolder() ? Codes.Done : SetupCodes.Leftovers;
    }

    /// <summary>正在运行的 EXE 删不掉但能改名，所以先把自己挪到旁边，删完文件夹，再登记下次开机删掉自己。</summary>
    static bool RemoveFolder()
    {
        string self = Environment.ProcessPath;
        bool inside = self.StartsWith(Folder + @"\", StringComparison.OrdinalIgnoreCase);
        bool clean = true;
        foreach (var file in Directory.EnumerateFiles(Folder, "*", SearchOption.AllDirectories).Where(x => !AppPaths.Same(x, self)).ToArray())
            try { File.Delete(file); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { clean = false; }
        if (inside)
        {
            string aside = Path.Combine(ProgramFiles, "Dukou.removed-" + Guid.NewGuid().ToString("N")[..8] + ".exe");
            File.Move(self, aside);
            const int UntilReboot = 4;
            if (!MoveFileEx(aside, null, UntilReboot)) clean = false;
        }
        if (clean) try { Directory.Delete(Folder, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { clean = false; }
        return clean;
    }

    static void Delete(string folder) { if (Directory.Exists(folder)) Directory.Delete(folder, true); }

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool MoveFileEx(string from, string to, int flags);
}
