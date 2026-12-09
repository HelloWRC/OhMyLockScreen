using System.Globalization;
using Windows.UI;

namespace OhMyLockScreen.Services.WebView;

/// <summary>Wallpaper Engine 浮点 RGB 字符串（"r g b"）与 UWP Color / Hex 之间的转换工具。</summary>
public static class WallpaperEngineColorHelper
{
    public static bool TryParse(string? raw, out Color color)
    {
        color = Colors.White;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var parts = raw.Split([' ', '\t', ','], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3)
        {
            return false;
        }

        if (!double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var r)
            || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var g)
            || !double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var b)
            || !double.IsFinite(r)
            || !double.IsFinite(g)
            || !double.IsFinite(b))
        {
            return false;
        }

        // Wallpaper Engine 颜色默认采用 0..1 归一化分量；仅当存在大于 1 的分量时兼容 0..255 输入。
        var is255Scale = r > 1.0 || g > 1.0 || b > 1.0;
        var scale = is255Scale ? 1.0 : 255.0;
        var rb = (byte)Math.Clamp(Math.Round(r * scale, MidpointRounding.AwayFromZero), 0, 255);
        var gb = (byte)Math.Clamp(Math.Round(g * scale, MidpointRounding.AwayFromZero), 0, 255);
        var bb = (byte)Math.Clamp(Math.Round(b * scale, MidpointRounding.AwayFromZero), 0, 255);

        color = Color.FromArgb(255, rb, gb, bb);
        return true;
    }

    public static Color ParseOrDefault(string? raw, Color fallback) =>
        TryParse(raw, out var parsed) ? parsed : fallback;

    public static string FormatWallpaperColor(Color color)
    {
        var r = FormatChannel(color.R / 255.0);
        var g = FormatChannel(color.G / 255.0);
        var b = FormatChannel(color.B / 255.0);
        return $"{r} {g} {b}";
    }

    public static string FormatHex(Color color) =>
        $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    private static string FormatChannel(double channel)
    {
        var rounded = Math.Round(Math.Clamp(channel, 0.0, 1.0), 4, MidpointRounding.AwayFromZero);
        return rounded.ToString("0.####", CultureInfo.InvariantCulture);
    }
}
