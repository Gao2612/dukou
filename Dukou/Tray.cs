using System;
using System.Linq;
using System.Windows;
using Forms = System.Windows.Forms;
namespace Dukou;

/// <summary>托盘图标和右键菜单。暂停中图标变成琥珀色；菜单里可以直接改每个应用的规则。</summary>
sealed class Tray : IDisposable
{
    readonly Guard guard;
    readonly Shell shell;
    readonly System.Drawing.Icon normal = Load("dukou"), paused = Load("dukou-paused");
    readonly Forms.NotifyIcon icon;

    public Tray(Guard guard, Shell shell)
    {
        this.guard = guard;
        this.shell = shell;
        var menu = new Forms.ContextMenuStrip();
        menu.Opening += (_, e) => { Fill(menu.Items); e.Cancel = false; };
        icon = new Forms.NotifyIcon { Text = "渡口", Icon = normal, ContextMenuStrip = menu };
        icon.DoubleClick += (_, _) => shell.Restore();
        icon.BalloonTipClicked += (_, _) => shell.Restore();
    }

    static System.Drawing.Icon Load(string name)
    {
        using var stream = Application.GetResourceStream(new Uri("pack://application:,,,/Dukou;component/Assets/" + name + ".ico")).Stream;
        return new System.Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize);
    }

    public void Show() => icon.Visible = true;
    public void Balloon(string text) => icon.ShowBalloonTip(4000, "渡口", text, Forms.ToolTipIcon.Warning);
    public void Dispose() { icon.Visible = false; icon.ContextMenuStrip?.Dispose(); icon.Dispose(); normal.Dispose(); paused.Dispose(); }

    string State => guard.Settings.Paused ? "已暂停全部限制" : guard.Last == null ? "正在检查出口" : guard.Last.Ok ? guard.Settings.ActiveName + "出口正常" : "出口：" + Regions.Describe(guard.Last.Region);

    public void ShowState()
    {
        icon.Icon = guard.Settings.Paused ? paused : normal;
        string text = "渡口 · " + State;
        icon.Text = text.Length > 60 ? text[..60] : text;
    }

    void Fill(Forms.ToolStripItemCollection items)
    {
        items.Clear();
        items.Add(new Forms.ToolStripMenuItem(State) { Enabled = false });
        items.Add("打开渡口", null, (_, _) => shell.Restore());
        items.Add(new Forms.ToolStripSeparator());
        // 有限制的排前面。太多时菜单会超出屏幕，其余的到主窗口里改。
        foreach (var item in guard.Items.OrderByDescending(x => x.Mode != 0).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).Take(12))
        {
            var entry = new Forms.ToolStripMenuItem(item.Name.Replace("&", "&&")) { ShortcutKeyDisplayString = item.ModeName };
            foreach (int mode in new[] { 0, 1, 2 })
            {
                var choice = new Forms.ToolStripMenuItem(AppRule.NameOf(mode)) { Checked = item.Mode == mode };
                choice.Click += (_, _) => Change(item, mode);
                entry.DropDownItems.Add(choice);
            }
            items.Add(entry);
        }
        if (guard.Items.Count > 0) items.Add(new Forms.ToolStripSeparator());
        if (guard.Settings.Paused) items.Add("恢复限制", null, (_, _) => Run(() => shell.Perform(guard.Resume)));
        else foreach (int minutes in new[] { 15, 30 }) items.Add("暂停全部限制 " + minutes + " 分钟", null, (_, _) => Run(() => shell.Pause(minutes)));
        items.Add(new Forms.ToolStripSeparator());
        items.Add("退出", null, (_, _) => shell.Dispatcher.BeginInvoke(shell.Close));
    }

    /// <summary>菜单里改的规则是永久的，管理员窗口就是确认。结果用气泡说，因为主窗口可能没开。</summary>
    void Change(AppRule item, int mode)
    {
        if (item.Mode == mode) return;
        Run(async () => { await shell.Perform(() => guard.Apply(item, mode, item.ExitOnFault, 0)); if (item.Mode != mode) Balloon(item.Name + " 没有改成「" + AppRule.NameOf(mode) + "」。"); });
    }

    void Run(Func<System.Threading.Tasks.Task> work) => shell.Dispatcher.BeginInvoke(async () => { try { await work(); } catch (Exception e) { guard.Log.Add("操作出错：" + e.Message); } });
}
