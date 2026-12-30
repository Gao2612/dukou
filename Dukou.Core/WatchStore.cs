using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;
namespace Dukou;

/// <summary>
/// 名单和记录放在 HKLM\SOFTWARE\Dukou：所有人能读，只有系统和管理员能改。
/// 有没有这个键，就是装没装看守的标志；键由安装程序建。
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WatchStore : IWatchStore
{
    const string Path = @"SOFTWARE\Dukou", BootMark = "本次开机";
    // 所有者写成管理员组：所有者永远能改权限，不能是平时登录的这个用户。
    const string Sddl = "O:BAG:BAD:P(A;OICI;KA;;;SY)(A;OICI;KA;;;BA)(A;OICI;KR;;;BU)";

    static RegistryKey Machine => RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
    static string LockFile => System.IO.Path.Combine(WatchTask.Folder, "watch.lock");

    public static WatchStore Open()
    {
        using var machine = Machine;
        using var key = machine.OpenSubKey(Path);
        return key == null ? null : new WatchStore();
    }

    /// <summary>安装时调用，要管理员权限。已经有的名单保留，权限重新设一遍。</summary>
    public static WatchStore Create()
    {
        using var machine = Machine;
        using var key = machine.CreateSubKey(Path, RegistryKeyPermissionCheck.ReadWriteSubTree);
        var security = new RegistrySecurity();
        security.SetSecurityDescriptorSddlForm(Sddl);
        key.SetAccessControl(security);
        return new WatchStore();
    }

    public static void Delete()
    {
        using var machine = Machine;
        machine.DeleteSubKeyTree(Path, false);
    }

    static T Load<T>(string name) where T : class
    {
        using var machine = Machine;
        using var key = machine.OpenSubKey(Path);
        return key?.GetValue(name) is string text ? DataFiles.Parse<T>(text) : null;
    }

    static void Save<T>(string name, T value)
    {
        using var machine = Machine;
        using var key = machine.OpenSubKey(Path, true) ?? throw new InvalidOperationException("看守没有安装");
        key.SetValue(name, DataFiles.Format(value));
    }

    public WatchList Read() => Load<WatchList>("List");
    public WatchStatus ReadStatus() => Load<WatchStatus>("Status");
    public void WriteStatus(WatchStatus status) => Save("Status", status);

    public void Write(WatchList list)
    {
        // 标记用「易失」的键：Windows 重启后它自己消失，不用算开机时间，改系统时钟也骗不过去。
        if (list.UsesBoot)
        {
            using var machine = Machine;
            using var key = machine.OpenSubKey(Path, true);
            key.CreateSubKey(BootMark, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryOptions.Volatile).Dispose();
        }
        Save("List", list);
    }

    public bool Rebooted
    {
        get { using var machine = Machine; using var mark = machine.OpenSubKey(Path + @"\" + BootMark); return mark == null; }
    }

    /// <summary>用一个只有管理员打得开的文件当锁。具名互斥量谁都能抢先占住，普通程序就能让看守一直等下去。</summary>
    public IDisposable Lock()
    {
        var security = new FileSecurity();
        security.SetSecurityDescriptorSddlForm("O:BAG:BAD:P(A;;FA;;;SY)(A;;FA;;;BA)");
        for (int i = 0; ; i++)
        {
            try { return new FileInfo(LockFile).Create(FileMode.OpenOrCreate, FileSystemRights.Write, FileShare.None, 1, FileOptions.None, security); }
            catch (IOException e) when (e is not (DirectoryNotFoundException or FileNotFoundException))
            {
                if (i >= 100) throw new TimeoutException("看守正在忙", e);
                Thread.Sleep(100);
            }
        }
    }
}
