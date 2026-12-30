using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Windows.Forms;
namespace Dukou.Setup;

/// <summary>安装程序自己的退出码，接在 <see cref="Codes"/> 后面。</summary>
static class SetupCodes
{
    public const int InUse = 20, NoPayload = 21, Declined = 22, NotAdministrator = 23, Leftovers = 24;

    public static string Text(int code) => code switch
    {
        InUse => "渡口的文件正在被使用。请先在右下角托盘图标上右键退出渡口，再试一次",
        NoPayload => "这个文件里没有带渡口的程序，请下载完整的安装文件",
        Declined => "没有通过管理员确认，什么都没改",
        NotAdministrator => "没有拿到管理员权限",
        Leftovers => "渡口已经卸载，但有几个文件没删掉",
        _ => Codes.Text(code),
    };
}

/// <summary>
/// 双击就是安装。界面和用户自己目录里的收尾用普通权限做，只有写 Program Files 和系统设置的那一步提权，整个过程弹一次管理员窗口。
/// --quiet 不弹任何对话框，只返回退出码，给自动测试用。
/// </summary>
static class Program
{
    static bool quiet;

    [STAThread]
    static int Main(string[] args)
    {
        quiet = args.Contains("--quiet");
        Application.EnableVisualStyles();
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        try
        {
            switch (args.FirstOrDefault())
            {
                case "--apply-install": return Machine.Logged(() => Machine.Install(args.Skip(1).ToArray()));
                case "--apply-uninstall": return Machine.Logged(() => Machine.Uninstall(args.Contains("--clear-rules")));
                case "--uninstall": return Uninstall(args.Contains("--clear-rules"));
            }
            return Machine.HasPayload ? Install() : Uninstall(false);
        }
        catch (Exception e) { return Finish(Codes.Error, "出错了：" + e.Message); }
    }

    static int Install()
    {
        bool update = Directory.Exists(Machine.Folder);
        string old = Personal.OldCopy;
        var list = Personal.WatchedApps(out string names);
        string text = (update ? "把渡口更新到 " : "安装渡口 ") + Machine.Version + "？\n\n位置：" + Machine.Folder
            + (old == null ? "" : "\n\n原来装在这里的旧版程序会删掉，指向它的快捷方式会改到新位置：\n" + old)
            + (names == "" ? "" : "\n\n后台看守会照这份名单看着规则，被删被改就补回：\n" + names)
            + "\n\n应用列表、设置和已有的限制都保留。接下来会弹一次管理员窗口。";
        if (!quiet && MessageBox.Show(text, "安装渡口", MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK) return SetupCodes.Declined;
        if (!WaitUntilClosed()) return SetupCodes.InUse;
        var plan = list?.Write(DataFiles.Default.Root) ?? [];
        int code;
        try { code = Elevate(["--apply-install", .. plan.Skip(1)]); }
        finally { if (plan.Length > 1) try { File.Delete(plan[1]); } catch (IOException) { } }
        if (code != Codes.Done) return Finish(code, "没有装上：" + SetupCodes.Text(code) + "。" + (code == Codes.Error ? "\n\n详情：" + Machine.ErrorLog : ""));
        var left = Personal.MoveToNewCopy();
        if (!quiet)
        {
            string note = left.Length == 0 ? "" : "\n\n旧版文件夹里有不是渡口的文件，没有动：\n" + old;
            if (MessageBox.Show("渡口装好了。" + note + "\n\n现在打开吗？", "安装渡口", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                // 借资源管理器来开：就算安装程序是「以管理员身份运行」的，渡口也还是普通权限。
                Process.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), "\"" + Machine.App + "\"");
        }
        return Codes.Done;
    }

    static int Uninstall(bool clear)
    {
        if (!Directory.Exists(Machine.Folder)) return Finish(SetupCodes.NoPayload, SetupCodes.Text(SetupCodes.NoPayload) + "。");
        if (!quiet)
        {
            if (MessageBox.Show("卸载渡口？\n\n应用列表、设置和日志会留着，重新安装后还能接着用。", "卸载渡口", MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.OK) return SetupCodes.Declined;
            int count = Firewall.Read().Rules?.Count(r => AppPaths.IsKey(r.Name)) ?? -1;
            if (count != 0)
            {
                var choice = MessageBox.Show("要同时解除全部限制吗？\n\n防火墙里" + (count < 0 ? "可能还有" : "有 " + count + " 条") + "渡口写的规则。\n\n选「是」：删掉规则，应用恢复正常联网。\n选「否」：规则留着，卸载后仍然限制这些应用。", "卸载渡口", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                if (choice == DialogResult.Cancel) return SetupCodes.Declined;
                clear = choice == DialogResult.Yes;
            }
        }
        if (!WaitUntilClosed()) return SetupCodes.InUse;
        int code = Elevate("--apply-uninstall", clear ? "--clear-rules" : null);
        return Finish(code, code == Codes.Done ? "渡口已经卸载。" + (clear ? "" : "\n\n如果选了保留规则，限制仍然有效。") : code == SetupCodes.Leftovers ? SetupCodes.Text(code) + "：\n" + Machine.Folder : "没有卸载：" + SetupCodes.Text(code) + "。");
    }

    static int Finish(int code, string text)
    {
        if (!quiet && code != SetupCodes.Declined) MessageBox.Show(text, "渡口", MessageBoxButtons.OK, code == Codes.Done ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        return code;
    }

    static bool WaitUntilClosed()
    {
        while (Process.GetProcessesByName("Dukou").Length > 0)
            if (quiet || MessageBox.Show("渡口正在运行。\n\n请在右下角托盘图标上点右键，选「退出」，再点「重试」。", "渡口", MessageBoxButtons.RetryCancel, MessageBoxIcon.Information) != DialogResult.Retry) return false;
        return true;
    }

    static int Elevate(params string[] args)
    {
        try
        {
            var start = new ProcessStartInfo(Environment.ProcessPath) { UseShellExecute = true, Verb = "runas", WorkingDirectory = Environment.SystemDirectory };
            foreach (var arg in args.Where(x => x != null)) start.ArgumentList.Add(arg);
            using var child = Process.Start(start);
            child.WaitForExit();
            return child.ExitCode;
        }
        // 1223 = 在管理员窗口点了「否」。
        catch (Win32Exception e) when (e.NativeErrorCode == 1223) { return SetupCodes.Declined; }
    }
}
