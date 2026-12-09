using Windows.Foundation;

namespace OhMyLockScreen.Shared.Helpers.UI;

internal enum BrushEditorPopupDirection
{
    Left,
    Right,
    Below,
    Above
}

internal readonly record struct BrushEditorPopupPlacement(
    double X,
    double Y,
    double MaxHeight,
    BrushEditorPopupDirection Direction);

/// <summary>Computes viewport-clamped popup placement, preferring the left side of the owning panel or trigger.</summary>
internal static class BrushEditorPopupLayout
{
    internal const double DefaultGap = 12;
    internal const double DefaultMargin = 12;
    internal const double MinMaxHeight = 120;
    internal const double PositionTolerance = 0.5;

    internal static bool NeedsUpdate(double current, double target, double tolerance = PositionTolerance) =>
        !double.IsFinite(current) || Math.Abs(current - target) > tolerance;

    internal static Point ClampPosition(
        Point position,
        Size popupSize,
        Size rootSize,
        double margin = DefaultMargin)
    {
        var rootWidth = Math.Max(0, rootSize.Width);
        var rootHeight = Math.Max(0, rootSize.Height);
        var maxHeight = Math.Max(MinMaxHeight, rootHeight - margin * 2);
        var popupWidth = Math.Max(0, popupSize.Width);
        var popupHeight = Math.Clamp(Math.Max(0, popupSize.Height), 0, maxHeight);
        var maxX = Math.Max(margin, rootWidth - popupWidth - margin);
        var maxY = Math.Max(margin, rootHeight - popupHeight - margin);
        return new Point(
            Math.Clamp(position.X, margin, maxX),
            Math.Clamp(position.Y, margin, maxY));
    }

    internal static BrushEditorPopupPlacement Compute(
        Rect anchorBounds,
        Rect? scopeBounds,
        Size popupSize,
        Size rootSize,
        double gap = DefaultGap,
        double margin = DefaultMargin)
    {
        var rootWidth = Math.Max(0, rootSize.Width);
        var rootHeight = Math.Max(0, rootSize.Height);
        var maxHeight = Math.Max(MinMaxHeight, rootHeight - margin * 2);
        var popupWidth = Math.Max(0, popupSize.Width);
        var popupHeight = Math.Clamp(Math.Max(0, popupSize.Height), 0, maxHeight);

        var maxX = Math.Max(margin, rootWidth - popupWidth - margin);
        var maxY = Math.Max(margin, rootHeight - popupHeight - margin);

        var anchorLeft = anchorBounds.X;
        var anchorTop = anchorBounds.Y;
        var anchorRight = anchorBounds.X + anchorBounds.Width;
        var anchorBottom = anchorBounds.Y + anchorBounds.Height;

        double x;
        double y;
        BrushEditorPopupDirection direction;

        // Prefer placing immediately outside the left edge of the owning panel (e.g. inspector) so it stays unobstructed.
        if (scopeBounds is { Width: > 0 } scope
            && scope.Width < rootWidth - margin
            && scope.X - gap - popupWidth >= margin)
        {
            x = scope.X - gap - popupWidth;
            y = Math.Clamp(anchorTop, margin, maxY);
            direction = BrushEditorPopupDirection.Left;
        }
        else if (anchorLeft - gap - popupWidth >= margin)
        {
            x = anchorLeft - gap - popupWidth;
            y = Math.Clamp(anchorTop, margin, maxY);
            direction = BrushEditorPopupDirection.Left;
        }
        else if (anchorRight + gap + popupWidth <= rootWidth - margin)
        {
            x = anchorRight + gap;
            y = Math.Clamp(anchorTop, margin, maxY);
            direction = BrushEditorPopupDirection.Right;
        }
        else
        {
            x = Math.Clamp(anchorLeft, margin, maxX);
            var belowY = anchorBottom + gap;
            var aboveY = anchorTop - gap - popupHeight;
            var spaceBelow = rootHeight - margin - belowY;
            var spaceAbove = anchorTop - gap - margin;
            if (spaceBelow >= popupHeight || spaceBelow >= spaceAbove)
            {
                y = Math.Clamp(belowY, margin, maxY);
                direction = BrushEditorPopupDirection.Below;
            }
            else
            {
                y = Math.Clamp(aboveY, margin, maxY);
                direction = BrushEditorPopupDirection.Above;
            }
        }

        return new BrushEditorPopupPlacement(
            Math.Clamp(x, margin, maxX),
            Math.Clamp(y, margin, maxY),
            maxHeight,
            direction);
    }
}
