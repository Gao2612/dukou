using System;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Media;
namespace Dukou;

/// <summary>「活动」页：按关键字筛选，异常和成功用颜色区分。</summary>
public partial class Shell
{
    sealed record LogRow(string Time, string Text, Brush Brush) { public override string ToString() => Time + "    " + Text; }

    void LogChanged() => Dispatcher.BeginInvoke(() => { if (NavLog.IsChecked == true) FilterLog(null, null); });

    void FilterLog(object o, RoutedEventArgs e)
    {
        if (NavLog.IsChecked != true) return;
        var all = guard.Log.Recent();
        var shown = LogLine.Filter(all, LogFilter.Text, OnlyWarnings.IsChecked == true).Select(x => new LogRow(x.Time, x.Text, Paint(x.Level switch { LogLevel.Warning => "Warn", LogLevel.Good => "Good", _ => "SwitchOff" }))).ToArray();
        LogRows.ItemsSource = shown;
        LogEmpty.Text = shown.Length > 0 ? "" : all.Length > 0 ? "没有符合的记录" : "还没有活动";
    }

    /// <summary>选了几行就复制那几行，没选就复制当前显示的全部。</summary>
    void CopyLog(object o, RoutedEventArgs e)
    {
        var lines = (LogRows.SelectedItems.Count > 0 ? LogRows.SelectedItems : LogRows.Items).Cast<LogRow>().ToArray();
        if (lines.Length == 0) return;
        try { Clipboard.SetText(string.Join(Environment.NewLine, lines.OrderByDescending(x => x.Time).Select(x => x.ToString()))); Say("已复制 " + lines.Length + " 行"); }
        catch (Exception) { Say("剪贴板被别的程序占着，请再试一次", false); }
    }

    void OpenLogFolder(object o, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + DataFiles.Default.Log + "\"") { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) { Say(ex.Message, false); }
    }
}
