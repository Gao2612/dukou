using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace Dukou;

/// <summary>应用列表里的一行，也给详情和选择框显示图标用。</summary>
public sealed class Row(AppRule rule, Func<string, Brush> brush) : INotifyPropertyChanged
{
    public AppRule Rule => rule;
    public string Name => rule.Name;
    public string File => rule.File;
    public ImageSource Icon => Icons.Of(rule.File);
    public string Letter => Name.Length == 0 ? "?" : Name[..1].ToUpperInvariant();
    public Visibility LetterVisibility => Icon == null ? Visibility.Visible : Visibility.Collapsed;
    public string Status { get; private set; } = rule.ModeName;
    public Brush StatusBrush { get; private set; }
    public event PropertyChangedEventHandler PropertyChanged;

    /// <summary>平时显示模式；规则有问题时改显示问题，一眼能看到。</summary>
    public void Show(RuleCheck check)
    {
        bool bad = check.Health == Health.Bad;
        Status = bad ? check.Short : rule.ModeName;
        StatusBrush = brush(bad ? "Warn" : rule.Mode switch { 1 => "Accent", 2 => "Danger", _ => "Quiet" });
        PropertyChanged?.Invoke(this, new(null));
    }

    // 读屏软件念列表项时用。
    public override string ToString() => Name + "，" + Status;
}

/// <summary>
/// 从程序文件里取它自己的图标。取 128 像素的一档，界面上最大显示 56，到 200% 缩放都不用放大。
/// 每个路径只取一次；取不到（文件没了、没有图标）返回 null，界面用名字首字代替。
/// </summary>
static class Icons
{
    const int Pixels = 128;
    static readonly Dictionary<string, ImageSource> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static ImageSource Of(string file)
    {
        if (string.IsNullOrEmpty(file)) return null;
        if (Cache.TryGetValue(file, out var known)) return known;
        return Cache[file] = Load(file) ?? LoadFromFamily(file);
    }

    /// <summary>程序重新出现或更新后，之前没取到的再试一次。</summary>
    public static void RetryMissing() { foreach (var file in new List<string>(Cache.Keys)) if (Cache[file] == null && File.Exists(file)) Cache.Remove(file); }

    // 启动壳可能没带图标，借同一应用其他版本位置上的。
    static ImageSource LoadFromFamily(string file) { foreach (var other in AppPaths.Family(file)) if (Load(other) is { } image) return image; return null; }

    static ImageSource Load(string file)
    {
        if (!File.Exists(file)) return null;
        var handles = new IntPtr[1];
        try
        {
            // 从资源里挑最接近的一档再缩放。ExtractAssociatedIcon 只给 32 像素，放大就糊。
            if (PrivateExtractIcons(file, 0, Pixels, Pixels, handles, new int[1], 1, 0) is 0 or uint.MaxValue || handles[0] == IntPtr.Zero) return null;
            var image = Imaging.CreateBitmapSourceFromHIcon(handles[0], Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        catch { return null; }
        finally { if (handles[0] != IntPtr.Zero) DestroyIcon(handles[0]); }
    }

    [DllImport("user32", CharSet = CharSet.Unicode, EntryPoint = "PrivateExtractIconsW")] static extern uint PrivateExtractIcons(string file, int index, int width, int height, IntPtr[] icons, int[] ids, uint count, uint flags);
    [DllImport("user32")] static extern bool DestroyIcon(IntPtr icon);
}
