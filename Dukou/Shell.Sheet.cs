using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
namespace Dukou;

/// <summary>窗口内的确认框、选择框和底部提示。回车确认、Esc 取消；有风险的操作默认停在「取消」上。</summary>
public partial class Shell
{
    TaskCompletionSource<bool> answer;
    IInputElement focusBefore;
    DispatcherTimer toastTimer;

    Task<bool> Present(string title, object body, string accept, bool risky = false, bool cancel = true, IInputElement focus = null)
    {
        answer?.TrySetResult(false);
        answer = new TaskCompletionSource<bool>();
        focusBefore = Keyboard.FocusedElement;
        SheetTitle.Text = title;
        SheetBody.Content = body;
        SheetAccept.Content = accept;
        SheetAccept.Style = (Style)FindResource(risky ? "Risky" : "Primary");
        SheetCancel.Visibility = Seen(cancel);
        Sheet.Visibility = Visibility.Visible;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () => Keyboard.Focus(focus ?? (risky ? SheetCancel : SheetAccept)));
        return answer.Task;
    }

    static ScrollViewer Words(string text) => new() { MaxHeight = 300, Focusable = false, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, LineHeight = 22, FontSize = 13.5 } };

    Task<bool> Ask(string title, string text, string accept, bool risky = false) => Present(title, Words(text), accept, risky);
    Task Tell(string title, string text) => Present(title, Words(text), "知道了", cancel: false);

    void SheetYes(object o, RoutedEventArgs e) => CloseSheet(true);
    void SheetNo(object o, RoutedEventArgs e) => CloseSheet(false);

    void CloseSheet(bool yes)
    {
        Sheet.Visibility = Visibility.Collapsed;
        SheetBody.Content = null;
        if (focusBefore != null) Keyboard.Focus(focusBefore);
        var waiting = answer;
        answer = null;
        waiting?.TrySetResult(yes);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (Sheet.Visibility != Visibility.Visible) return;
        if (e.Key == Key.Escape) { CloseSheet(false); e.Handled = true; }
        else if (e.Key == Key.Enter && e.OriginalSource is not Button && SheetAccept.IsEnabled) { CloseSheet(true); e.Handled = true; }
    }

    /// <summary>底部弹一句话。失败的停留久一点。</summary>
    public void Say(string text, bool good = true)
    {
        if (string.IsNullOrEmpty(text)) return;
        ToastText.Text = text;
        Toast.Visibility = Visibility.Visible;
        toastTimer?.Stop();
        toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(good ? 5 : 12) };
        toastTimer.Tick += (s, _) => { ((DispatcherTimer)s).Stop(); Toast.Visibility = Visibility.Collapsed; };
        toastTimer.Start();
    }
}
