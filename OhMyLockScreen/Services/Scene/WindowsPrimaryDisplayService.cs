using System.Runtime.InteropServices;
using Windows.Graphics.Display;

namespace OhMyLockScreen.Services.Scene;

/// <summary>查询主屏幕逻辑分辨率（优先使用 Win32 主显示器有效 DPI 与像素尺寸，回退到当前视图或默认 1920×1080）。</summary>
public sealed unsafe class WindowsPrimaryDisplayService : IPrimaryDisplayService
{
    private const uint MonitorDefaultToPrimary = 1;
    private const int MdtEffectiveDpi = 0;
    private const double StandardDpi = 96.0;

    public (int Width, int Height) GetPrimaryLogicalResolution()
    {
        if (TryQueryPrimaryMonitor(&GetPrimaryLogicalResolutionCore, out var width, out var height))
        {
            return (width, height);
        }

        try
        {
            var display = DisplayInformation.GetForCurrentView();
            var scale = display.RawPixelsPerViewPixel;
            if (double.IsFinite(scale) && scale > 0
                && display.ScreenWidthInRawPixels > 0
                && display.ScreenHeightInRawPixels > 0)
            {
                var logicalWidth = (int)Math.Round(display.ScreenWidthInRawPixels / scale, MidpointRounding.AwayFromZero);
                var logicalHeight = (int)Math.Round(display.ScreenHeightInRawPixels / scale, MidpointRounding.AwayFromZero);
                if (logicalWidth > 0 && logicalHeight > 0)
                {
                    return (logicalWidth, logicalHeight);
                }
            }
        }
        catch
        {
        }

        return (EditorCanvasViewport.DefaultPrimaryWidth, EditorCanvasViewport.DefaultPrimaryHeight);
    }

    private static bool TryQueryPrimaryMonitor(
        delegate*<out int, out int, bool> query,
        out int width,
        out int height)
    {
        try
        {
            return query(out width, out height);
        }
        catch
        {
            width = 0;
            height = 0;
            return false;
        }
    }

    private static bool GetPrimaryLogicalResolutionCore(out int width, out int height)
    {
        width = 0;
        height = 0;

        var monitor = MonitorFromPoint(default, MonitorDefaultToPrimary);
        if (monitor == 0)
        {
            return false;
        }

        var info = new MonitorInfo
        {
            Size = (uint)sizeof(MonitorInfo)
        };
        if (GetMonitorInfoW(monitor, &info) == 0)
        {
            return false;
        }

        var pixelWidth = info.Monitor.Right - info.Monitor.Left;
        var pixelHeight = info.Monitor.Bottom - info.Monitor.Top;
        if (pixelWidth <= 0 || pixelHeight <= 0)
        {
            return false;
        }

        uint dpiX = 96;
        uint dpiY = 96;
        if (GetDpiForMonitor(monitor, MdtEffectiveDpi, &dpiX, &dpiY) < 0 || dpiX == 0 || dpiY == 0)
        {
            var fallbackScale = 1.0;
            try
            {
                var display = DisplayInformation.GetForCurrentView();
                if (double.IsFinite(display.RawPixelsPerViewPixel) && display.RawPixelsPerViewPixel > 0)
                {
                    fallbackScale = display.RawPixelsPerViewPixel;
                }
            }
            catch
            {
            }

            dpiX = (uint)Math.Round(StandardDpi * fallbackScale, MidpointRounding.AwayFromZero);
            dpiY = dpiX;
        }

        width = Math.Max(1, (int)Math.Round(pixelWidth * StandardDpi / dpiX, MidpointRounding.AwayFromZero));
        height = Math.Max(1, (int)Math.Round(pixelHeight * StandardDpi / dpiY, MidpointRounding.AwayFromZero));
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point32
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect32
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public uint Size;
        public Rect32 Monitor;
        public Rect32 Work;
        public uint Flags;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint MonitorFromPoint(Point32 pt, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetMonitorInfoW(nint hMonitor, MonitorInfo* lpmi);

    [DllImport("shcore.dll", ExactSpelling = true)]
    private static extern int GetDpiForMonitor(nint hMonitor, int dpiType, uint* dpiX, uint* dpiY);
}
