using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace Dukou;

/// <summary>列表里的一行。</summary>
public sealed class Row(AppRule rule, bool dark)
{
    public AppRule Rule => rule;
    public string Name => rule.Name;
    public string File => rule.File;
    public string Status => rule.ModeName;
    public string Color => rule.Mode switch { 1 => dark ? "#6FD3B8" : "#116758", 2 => dark ? "#E8928C" : "#A7332B", _ => dark ? "#9AA6AD" : "#697982" };
    public ImageSource Icon => Icons.Of(rule.File);
}

/// <summary>程序图标，每个路径只取一次。</summary>
static class Icons
{
    static readonly Dictionary<string, ImageSource> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static ImageSource Of(string file)
    {
        if (Cache.TryGetValue(file, out var known)) return known;
        ImageSource image = null;
        try
        {
            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(file);
            image = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
        }
        catch { }
        return Cache[file] = image;
    }
}
