using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Win32;
namespace Dukou;

/// <summary>Guard 要的那些系统能力的真实实现。</summary>
sealed class WindowsHost : IHost
{
    readonly RegionProbe probe = new();

    public async Task<int> Elevate(Plan plan)
    {
        var args = plan.Write(DataFiles.Default.Root);
        try
        {
            var start = new ProcessStartInfo(Environment.ProcessPath) { UseShellExecute = true, Verb = "runas" };
            foreach (var arg in args) start.ArgumentList.Add(arg);
            using var child = await Task.Run(() => Process.Start(start)) ?? throw new InvalidOperationException("管理员窗口没能打开");
            await child.WaitForExitAsync();
            return child.ExitCode;
        }
        // 1223 = 用户在管理员窗口点了「否」。
        catch (Win32Exception e) when (e.NativeErrorCode == 1223) { throw new OperationCanceledException(e.Message, e); }
        finally { try { File.Delete(args[1]); } catch { } }
    }

    public FirewallState ReadFirewall() => Firewall.Read();
    public WatchState ReadWatch()
    {
        try { return WatchStore.Open() is { } store && store.Read() is { } list ? new(list, store.ReadStatus() ?? new()) : null; }
        catch { return null; }
    }
    public string[] RunningPrograms() => [.. Programs().Select(x => x.Path).Distinct(StringComparer.OrdinalIgnoreCase)];
    public Task<RegionResult> Region(Settings settings, bool fresh) => probe.Check("http://" + settings.ProxyAddress, fresh);

    public async Task<string> CoreVersion()
    {
        var found = await Task.Run(Mihomo.Find);
        if (found is not { } core) return Mihomo.Unavailable;
        core.Client.Dispose();
        return core.Version;
    }

    /// <summary>连上 Clash 的控制接口；没在运行返回 null。</summary>
    public static async Task<Mihomo> Clash() => (await Task.Run(Mihomo.Find))?.Client;

    static readonly RegionProbe EntryProbe = new();
    /// <summary>从检测入口出去，查专用线路的出口。</summary>
    public static Task<RegionResult> EntryRegion(Settings settings, bool fresh) => EntryProbe.Check("http://127.0.0.1:" + (settings.EntryPort + 1), fresh);

    public static bool Listening(int port)
    {
        try { return System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(x => x.Port == port); }
        catch { return true; }
    }

    /// <summary>应用名单放在 Clash Verge 自己的数据目录里，因为内核只肯读那里面的文件。装的是便携版时，目录在程序旁边。</summary>
    public static string EntryList()
    {
        const string id = "io.github.clash-verge-rev.clash-verge-rev";
        var places = new List<string> { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), id) };
        places.InsertRange(0, Programs().Where(x => Path.GetFileName(x.Path).Equals("clash-verge.exe", StringComparison.OrdinalIgnoreCase)).Select(x => Path.Combine(Path.GetDirectoryName(x.Path), ".config", id)));
        return places.FirstOrDefault(Directory.Exists) is { } folder ? Path.Combine(folder, EntryScript.ListFile) : null;
    }

    /// <summary>运行中的程序和路径。不用 Process.MainModule：它慢，而且碰到权限更高的进程就抛异常。</summary>
    public static IEnumerable<(int Id, string Path)> Programs()
    {
        foreach (var process in Process.GetProcesses())
        {
            int id = process.Id;
            process.Dispose();
            if (PathOf(id) is { } path) yield return (id, path);
        }
    }

    static string PathOf(int id)
    {
        const uint QueryLimited = 0x1000;
        IntPtr handle = OpenProcess(QueryLimited, false, id);
        if (handle == IntPtr.Zero) return null;
        try
        {
            var buffer = new StringBuilder(1024);
            int size = buffer.Capacity;
            return QueryFullProcessImageName(handle, 0, buffer, ref size) ? buffer.ToString() : null;
        }
        finally { CloseHandle(handle); }
    }

    [DllImport("kernel32", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int id);
    [DllImport("kernel32")] static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool QueryFullProcessImageName(IntPtr handle, int flags, StringBuilder path, ref int size);

    /// <summary>请求应用正常关闭窗口（等于点右上角的叉），不强制结束。</summary>
    public static bool AskToClose(int id)
    {
        try { using var p = Process.GetProcessById(id); return p.MainWindowHandle != IntPtr.Zero && p.CloseMainWindow(); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception) { return false; }
    }

    public static bool SystemProxyMatches(Settings settings)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings");
            return key?.GetValue("ProxyEnable") is 1 && SystemProxy.Matches(key.GetValue("ProxyServer") as string, settings);
        }
        catch { return false; }
    }

    public static bool DarkMode()
    {
        try { using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"); return key?.GetValue("AppsUseLightTheme") is 0; }
        catch { return false; }
    }

    /// <summary>Claude Desktop 可能装在哪；商店版和正在运行的也算。</summary>
    public static string FindClaude(string saved, IEnumerable<string> running)
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return new[] { saved, Path.Combine(local, @"AnthropicClaude\claude.exe"), Path.Combine(local, @"Programs\Claude\Claude.exe"), Path.Combine(local, @"Claude\Claude.exe") }
            .Concat(running).FirstOrDefault(IsClaude);
    }

    public static bool IsClaude(string file) => AppPaths.Allowed(file) && File.Exists(file) && Path.GetFileName(file).Equals("Claude.exe", StringComparison.OrdinalIgnoreCase)
        && !file.Contains(@"\.local\bin\", StringComparison.OrdinalIgnoreCase) && !file.Contains(@"\claude-code\", StringComparison.OrdinalIgnoreCase);
}
