using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace Dukou;

/// <summary>
/// Dukou.exe --test：在这台电脑上走一遍只读的检查，把界面画成 preview.png，结果写进 test.txt。
/// 判断逻辑由 Dukou.Tests 覆盖，这里只看必须在 Windows 上才知道的事。
/// </summary>
static class SelfTest
{
    public static int Run(string[] args)
    {
        var files = DataFiles.Default;
        Directory.CreateDirectory(files.Root);
        var host = new WindowsHost();
        var guard = new Guard(files, host);
        guard.Reload().GetAwaiter().GetResult();
        var window = new Shell(guard);
        if (args.Contains("--claude")) window.ShowClaude();
        Render(window, Path.Combine(files.Root, "preview.png"));
        int links = 0;
        foreach (var link in Directory.GetFiles(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "*.lnk")) try { AppPaths.Resolve(link); links++; } catch { }
        int dry = Firewall.Write(Firewall.Policy(), Firewall.NewRule, Environment.ProcessPath, 1, true);
        var region = Task.Run(() => host.Region(guard.Settings, true)).Result.Region;
        var state = guard.State;
        File.WriteAllText(Path.Combine(files.Root, "test.txt"), string.Join(" / ",
            links + " links", region, Task.Run(host.CoreVersion).Result, "dry " + dry, "active " + guard.Settings.ActiveRegion, "regions " + string.Join(",", guard.Settings.ExpectedRegions),
            "port " + guard.Settings.ProxyPort, "firewall " + (state.Off ? "off" : "on"), "running " + guard.Running.Length, "dukou-rules " + (state.Rules == null ? "unreadable" : state.Rules.Length.ToString())));
        window.Dispose();
        return dry == Codes.Done && state.Rules != null ? Codes.Done : 9;
    }

    static void Render(Window window, string path, double scale = 1)
    {
        var panel = (FrameworkElement)window.Content;
        var size = new Size(window.Width, window.Height);
        panel.Measure(size); panel.Arrange(new Rect(size)); panel.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)(size.Width * scale), (int)(size.Height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(panel);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = File.Create(path);
        encoder.Save(output);
    }
}
