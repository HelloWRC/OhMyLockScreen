namespace OhMyLockScreen.Models.Editor;

internal readonly record struct DockResizeAnchor(double PointerStart, double ExtentStart, bool Reversed)
{
    public double At(double position) => ExtentStart + (Reversed ? PointerStart - position : position - PointerStart);
}

internal readonly record struct DockBand(double Size, double FirstRatio, double Gap)
{
    public static double SplitRatio(double requested, double available, double minimum)
    {
        if (available <= 2 * minimum) return 0.5;
        return Math.Clamp(requested, minimum, available - minimum) / available;
    }

    public static DockBand Measure(double size, double length, double minimum, double ratio, bool first, bool second)
    {
        if (!first && !second) return default;
        if (!first || !second) return new DockBand(size, first ? 1 : 0, 0);

        var gap = Math.Min(EditorDockGeometry.Gutter, Math.Max(0, length));
        var available = length - gap;
        return new DockBand(size, SplitRatio(ratio * available, available, minimum), gap);
    }

    public DockBand Interpolate(DockBand target, double progress)
    {
        if (progress <= 0) return this;
        if (progress >= 1) return target;
        var size = double.Lerp(Size, target.Size, progress);
        // 整栏进出时保持栏内分组比例，避免同时沿两个方向拉伸内容。
        if (Size == 0) return target with { Size = size };
        if (target.Size == 0) return this with { Size = size };
        return new DockBand(size, double.Lerp(FirstRatio, target.FirstRatio, progress), double.Lerp(Gap, target.Gap, progress));
    }
}

internal readonly record struct EditorDockGeometry(DockBand Left, DockBand Right, DockBand Bottom)
{
    public const double RailWidth = 48;
    public const double Gutter = 8;
    public const double CanvasMinimum = 160;

    public double LeftInset => RailWidth + Left.Size;
    public double RightInset => RailWidth + Right.Size;

    public static EditorDockGeometry Measure(EditorDockLayout layout, double width, double height, bool maximized,
        bool leftTop, bool leftBottom, bool rightTop, bool rightBottom, bool bottomLeft, bool bottomRight)
    {
        var inner = Math.Max(0, width - 2 * RailWidth);
        var left = leftTop || leftBottom;
        var right = rightTop || rightBottom;
        var bottom = bottomLeft || bottomRight;

        // 两侧留白由展开的面板占用。空栏只保留图标栏本身。
        var count = (left ? 1 : 0) + (right ? 1 : 0);
        var room = maximized ? inner : Math.Max(0, inner - Math.Min(CanvasMinimum, inner / 3));
        var leftWidth = left ? layout.LeftWidth + 2 * Gutter : 0;
        var rightWidth = right ? layout.RightWidth + 2 * Gutter : 0;
        if (maximized)
        {
            leftWidth = left ? inner : 0;
            rightWidth = right ? inner : 0;
        }
        else if (leftWidth + rightWidth > room)
        {
            var minimum = Math.Min(EditorDockLayout.MinimumWidth + 2 * Gutter, room / count);
            var preferred = room * leftWidth / (leftWidth + rightWidth);
            leftWidth = left ? Math.Clamp(preferred, minimum, room - (right ? minimum : 0)) : 0;
            rightWidth = right ? room - leftWidth : 0;
        }

        var bottomHeight = bottom ? height : 0;
        if (bottom && !maximized)
        {
            bottomHeight = Math.Min(layout.BottomHeight + Gutter, height - Math.Min(CanvasMinimum, height / 3));
        }
        // 侧栏上下各有 1 DIP 边框，两行和分隔条共享边框以内的空间。
        var topHeight = Math.Max(0, height - bottomHeight - 2);
        return new EditorDockGeometry(
            DockBand.Measure(leftWidth, topHeight, EditorDockLayout.MinimumHeight, layout.LeftRatio, leftTop, leftBottom),
            DockBand.Measure(rightWidth, topHeight, EditorDockLayout.MinimumHeight, layout.RightRatio, rightTop, rightBottom),
            DockBand.Measure(bottomHeight, inner - 2 * Gutter, EditorDockLayout.MinimumWidth, layout.BottomRatio, bottomLeft, bottomRight));
    }

    public EditorDockGeometry Interpolate(EditorDockGeometry target, double progress) => new(
        Left.Interpolate(target.Left, progress),
        Right.Interpolate(target.Right, progress),
        Bottom.Interpolate(target.Bottom, progress));
}
