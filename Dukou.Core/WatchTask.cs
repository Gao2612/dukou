using System.Runtime.Versioning;
using System.Xml.Linq;
namespace Dukou;

/// <summary>
/// 看守用的两个 Windows 定时任务，都以 SYSTEM 运行 Dukou.Keeper.exe：
/// 「规则变动」在防火墙日志里出现改动时马上跑，「每分钟」兜底，也管到点恢复和到期解除。
/// </summary>
public static class WatchTask
{
    const string TaskFolder = @"\Dukou", OnChange = "规则变动", EveryMinute = "每分钟";
    // 默认权限会让注册任务的这个用户也能改和删，所以写明：系统和管理员能改，其他人只能看。
    const string Sddl = "O:BAG:BAD:P(A;;FA;;;SY)(A;;FA;;;BA)(A;;FR;;;BU)";
    const string LogName = "Microsoft-Windows-Windows Firewall With Advanced Security/Firewall";
    /// <summary>规则被加、改、删，和防火墙整个重置。前四个在 Windows 11 上实测过；后几个是较早的 Windows 用的编号。</summary>
    static readonly int[] Changes = [2097, 2099, 2052, 2004, 2005, 2006], Resets = [2060, 2032, 2033];

    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Dukou");
    public static string Program => Path.Combine(Folder, "Dukou.Keeper.exe");

    /// <summary>看守自己写的规则也会记进日志，按程序路径排除掉，不然每次都会再叫醒自己一次。</summary>
    public static string Query(string program)
    {
        static string Any(int[] ids) => string.Join(" or ", ids.Select(x => "EventID=" + x));
        XElement Select(string text) => new("Select", new XAttribute("Path", LogName), text);
        return new XElement("QueryList", new XElement("Query", new XAttribute("Id", 0), new XAttribute("Path", LogName),
            Select("*[System[(" + Any(Changes) + ")]] and *[EventData[Data[@Name='ModifyingApplication']!='" + program + "']]"),
            Select("*[System[(" + Any(Resets) + ")]]"))).ToString(SaveOptions.DisableFormatting);
    }

    public static string Xml(string program, bool onChange)
    {
        XNamespace n = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        XElement E(string name, params object[] content) => new(n + name, content);
        XElement[] triggers = onChange
            ? [E("EventTrigger", E("Enabled", "true"), E("Subscription", Query(program)))]
            : [E("BootTrigger", E("Enabled", "true")), E("TimeTrigger", E("Repetition", E("Interval", "PT1M"), E("StopAtDurationEnd", "false")), E("StartBoundary", "2026-01-01T00:00:00"), E("Enabled", "true"))];
        return new XDocument(E("Task", new XAttribute("version", "1.2"),
            E("RegistrationInfo", E("Description", onChange ? "渡口：防火墙规则被删或被改时，马上按名单补回。" : "渡口：每分钟核对一次规则，处理到点的暂停和临时规则。")),
            E("Triggers", triggers),
            E("Principals", E("Principal", new XAttribute("id", "A"), E("UserId", "S-1-5-18"), E("RunLevel", "HighestAvailable"))),
            // 默认用电池时不跑、错过了不补、同时只跑一个；前两条要反过来。
            E("Settings", E("MultipleInstancesPolicy", "IgnoreNew"), E("DisallowStartIfOnBatteries", "false"), E("StopIfGoingOnBatteries", "false"), E("StartWhenAvailable", "true"), E("ExecutionTimeLimit", "PT1M"), E("Priority", 5), E("Enabled", "true")),
            E("Actions", new XAttribute("Context", "A"), E("Exec", E("Command", program), E("Arguments", onChange ? "change" : "minute"))))).ToString();
    }

    [SupportedOSPlatform("windows")]
    static dynamic Service()
    {
        dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true));
        service.Connect();
        return service;
    }

    [SupportedOSPlatform("windows")]
    public static void Register()
    {
        dynamic service = Service(), folder;
        try { folder = service.GetFolder(TaskFolder); folder.SetSecurityDescriptor(Sddl, 0); }
        catch (Exception e) when (e is IOException) { folder = service.GetFolder(@"\").CreateFolder(TaskFolder, Sddl); }
        const int CreateOrUpdate = 6, ServiceAccount = 5;
        foreach (bool onChange in new[] { false, true })
            folder.RegisterTask(onChange ? OnChange : EveryMinute, Xml(Program, onChange), CreateOrUpdate, null, null, ServiceAccount, Sddl).Run(null);
    }

    /// <summary>停掉并删除两个任务，等正在跑的那次结束。没有装过也不算错。</summary>
    [SupportedOSPlatform("windows")]
    public static void Unregister()
    {
        dynamic service = Service(), folder;
        try { folder = service.GetFolder(TaskFolder); } catch (IOException) { return; }
        foreach (var name in new[] { OnChange, EveryMinute })
        {
            dynamic task;
            try { task = folder.GetTask(name); } catch (IOException) { continue; }
            task.Enabled = false;
            for (int i = 0; i < 150 && (int)task.GetInstances(0).Count > 0; i++) Thread.Sleep(100);
            task.Stop(0);
            folder.DeleteTask(name, 0);
        }
        service.GetFolder(@"\").DeleteFolder(TaskFolder, 0);
    }
}
