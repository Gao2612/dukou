using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
namespace Dukou;

/// <summary>浅色和深色两套颜色，对应 Theme.xaml 里的键。</summary>
static class Theme
{
    static readonly Dictionary<string, (string Light, string Dark)> Colors = new()
    {
        ["Back"] = ("#F2F4F5", "#0F1213"), ["Side"] = ("#E8ECED", "#161A1C"), ["Card"] = ("#FFFFFF", "#1C2123"), ["Ink"] = ("#13191B", "#EDF1F2"), ["Quiet"] = ("#5F6A70", "#9AA6AC"),
        ["Line"] = ("#E6E9EB", "#2B3235"), ["Fill"] = ("#EEF1F2", "#2A3033"), ["FillHover"] = ("#E2E7E9", "#353D41"), ["Segment"] = ("#FFFFFF", "#4A5458"),
        ["Accent"] = ("#0E7763", "#3FC4A7"), ["AccentHover"] = ("#0B6655", "#57D3B8"), ["OnAccent"] = ("#FFFFFF", "#04231C"), ["Tint"] = ("#E0F0EC", "#17362F"),
        ["Good"] = ("#127A55", "#4FCB9B"), ["Warn"] = ("#965900", "#E9B05C"), ["WarnTint"] = ("#FBF1DF", "#33290F"), ["Danger"] = ("#C5372C", "#F0837A"),
        ["SwitchOff"] = ("#C9D0D3", "#4B555A"), ["Shade"] = ("#66101617", "#99000000"),
    };

    public static void Apply(Window window, bool dark)
    {
        foreach (var (key, pair) in Colors)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark ? pair.Dark : pair.Light));
            brush.Freeze();
            window.Resources[key] = brush;
        }
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;
        // 20 = 深色边框，33 = 圆角（2 是标准圆角）。Windows 10 不认识后一个，返回错误也没关系。
        int on = dark ? 1 : 0, round = 2;
        _ = DwmSetWindowAttribute(handle, 20, ref on, sizeof(int));
        _ = DwmSetWindowAttribute(handle, 33, ref round, sizeof(int));
    }

    [DllImport("dwmapi")] static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
