using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
namespace Dukou;

static class Program
{
    /// <summary>
    /// 命令行和界面的入口。--plan、--rule、--pauseall、--restoreall 会以管理员身份运行：
    /// 它们只返回退出码，不往用户目录写任何文件，免得被人用目录链接借管理员的手改别处。
    /// </summary>
    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            switch (args.FirstOrDefault())
            {
                case "--plan": return args.Length != 3 ? Codes.BadArguments : Plan.Read(args[1], args[2]) is { } plan ? Carry(plan) : Codes.PlanChanged;
                case "--rule": return RuleCommand(args);
                case "--pauseall": return Carry(new Plan { Clear = true });
                case "--restoreall": return RestoreCommand();
                case "--status": return StatusCommand();
                case "--test": return SelfTest.Run(args);
            }
        }
        catch { return Codes.Error; }
        return Desktop();
    }

    /// <summary>装了看守时，同时更新它的名单。</summary>
    static int Carry(Plan plan) => plan.Run(Firewall.Policy(), Firewall.NewRule, WatchStore.Open());

    static int RuleCommand(string[] args)
    {
        if (args.Length != 3 || !int.TryParse(args[2], out int mode) || mode is < 0 or > 2) return Codes.BadArguments;
        if (mode > 0) return Carry(new Plan { Set = [new() { File = args[1], Mode = mode }] });
        return AppPaths.Allowed(args[1]) ? Carry(new Plan { Remove = [AppPaths.Key(args[1])] }) : Codes.Refused;
    }

    /// <summary>给脚本用：按当前账号的 rules.json 重写。找不到列表算失败，不能当成「没什么要恢复」。</summary>
    static int RestoreCommand()
    {
        var items = RuleStore.Load(DataFiles.Default, null, out var problem);
        if (items == null || problem != null) return Codes.NoList;
        var plan = new Plan { Resume = true };
        foreach (var item in items.Where(x => x.Mode != 0 && !Expiry.Passed(x.ExpiresAt)))
            foreach (var file in AppPaths.Family(item.File).Where(x => File.Exists(x) && AppPaths.Allowed(x))) plan.Set.Add(new() { File = file, Mode = item.Mode, ExpiresAt = item.ExpiresAt });
        return Carry(plan);
    }

    static int StatusCommand()
    {
        var host = new WindowsHost();
        var settings = Settings.Load(DataFiles.Default, out _);
        var state = host.ReadFirewall();
        var status = new Dictionary<string, object>
        {
            ["settings"] = settings,
            ["region"] = Task.Run(() => host.Region(settings, true)).Result.Region,
            ["core"] = Task.Run(host.CoreVersion).Result,
            ["firewallOff"] = state.Off,
            ["policyOverrides"] = state.PolicyOverrides,
            ["rules"] = state.Rules,
        };
        DataFiles.WriteAtomic(Path.Combine(DataFiles.Default.Root, "status.json"), DataFiles.Format(status));
        return Codes.Done;
    }

    static int Desktop()
    {
        using var mutex = new Mutex(true, @"Local\DukouMain", out bool first);
        using var show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\DukouShow");
        if (!first) { show.Set(); return Codes.Done; }
        ActivityLog log = null;
        try
        {
            var guard = new Guard(DataFiles.Default, new WindowsHost());
            log = guard.Log;
            var app = new Application();
            app.DispatcherUnhandledException += (_, e) =>
            {
                // 界面上某一步出错不应该让监测整个停掉。
                log.Add("界面出错：" + e.Exception.GetType().Name + " " + e.Exception.Message);
                e.Handled = app.MainWindow is { IsLoaded: true };
            };
            var window = new Shell(guard);
            app.SessionEnding += (_, _) => window.LeaveQuietly();
            ThreadPool.RegisterWaitForSingleObject(show, (_, _) => window.Dispatcher.BeginInvoke(new Action(window.Restore)), null, -1, false);
            return app.Run(window);
        }
        catch (Exception e)
        {
            log?.Add("启动失败：" + e.Message);
            MessageBox.Show(e.Message, "渡口打不开");
            return Codes.Error;
        }
    }
}
