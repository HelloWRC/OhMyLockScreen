using OhMyLockScreen.Models.Display;

namespace OhMyLockScreen.Helpers.UI;

public readonly record struct MonitorTileLayout(
    double Left,
    double Top,
    double Width,
    double Height);

/// <summary>按真实虚拟桌面坐标与分辨率比例，将多台显示器等比缩放并居中排布到目标画布。</summary>
public static class MonitorTopologyLayout
{
    public static IReadOnlyList<MonitorTileLayout> Calculate(
        IReadOnlyList<DisplayMonitorInfo> monitors,
        double containerWidth,
        double containerHeight,
        double gap = 6.0,
        double padding = 8.0)
    {
        if (monitors.Count == 0 || containerWidth <= 0 || containerHeight <= 0)
        {
            return [];
        }

        var minX = int.MaxValue;
        var minY = int.MaxValue;
        var maxX = int.MinValue;
        var maxY = int.MinValue;

        foreach (var monitor in monitors)
        {
            var right = monitor.Left + Math.Max(1, monitor.Width);
            var bottom = monitor.Top + Math.Max(1, monitor.Height);
            if (monitor.Left < minX) minX = monitor.Left;
            if (monitor.Top < minY) minY = monitor.Top;
            if (right > maxX) maxX = right;
            if (bottom > maxY) maxY = bottom;
        }

        var totalWidth = Math.Max(1.0, (double)maxX - minX);
        var totalHeight = Math.Max(1.0, (double)maxY - minY);

        var safePadding = Math.Max(0.0, Math.Min(padding, Math.Min(containerWidth, containerHeight) * 0.2));
        var availableWidth = Math.Max(1.0, containerWidth - safePadding * 2.0);
        var availableHeight = Math.Max(1.0, containerHeight - safePadding * 2.0);

        var scale = Math.Min(availableWidth / totalWidth, availableHeight / totalHeight);
        var scaledTotalWidth = totalWidth * scale;
        var scaledTotalHeight = totalHeight * scale;

        var offsetX = (containerWidth - scaledTotalWidth) * 0.5;
        var offsetY = (containerHeight - scaledTotalHeight) * 0.5;

        var safeGap = Math.Max(0.0, gap);
        var layouts = new MonitorTileLayout[monitors.Count];

        for (var i = 0; i < monitors.Count; i++)
        {
            var monitor = monitors[i];
            var rawLeft = offsetX + (monitor.Left - minX) * scale;
            var rawTop = offsetY + (monitor.Top - minY) * scale;
            var rawWidth = Math.Max(1.0, monitor.Width) * scale;
            var rawHeight = Math.Max(1.0, monitor.Height) * scale;

            var halfGap = monitors.Count > 1
                ? Math.Min(safeGap * 0.5, Math.Min(rawWidth, rawHeight) * 0.12)
                : 0.0;

            layouts[i] = new MonitorTileLayout(
                Left: rawLeft + halfGap,
                Top: rawTop + halfGap,
                Width: Math.Max(1.0, rawWidth - halfGap * 2.0),
                Height: Math.Max(1.0, rawHeight - halfGap * 2.0));
        }

        return layouts;
    }
}
