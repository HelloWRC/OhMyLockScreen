using System.Globalization;
using OhMyLockScreen.Shared.Helpers.UI;
using OhMyLockScreen.ViewModels;
using Windows.Foundation;

namespace OhMyLockScreen.Services.Scene;

internal enum AxisSnapMode
{
    None,
    Move,
    MinEdge,
    MaxEdge
}

/// <summary>在父容器面板空间中计算 Figma 风格的边缘、中线、贴合与等距吸附及参考线。</summary>
internal static class SceneAlignmentSnapping
{
    internal const double DefaultScreenSnapThresholdPx = 5.0;
    internal const double MinResizeSize = 8.0;

    private const double MatchTolerance = 0.01;
    private const double EdgePreferenceMargin = 0.5;
    private const double CrossMarkerHalfSizePx = 2.5;
    private const double SpacingCapHalfSizePx = 3.0;
    private const double MinAxisScale = 0.05;

    internal readonly record struct AlignmentGuide(
        bool IsVertical,
        double Position,
        double SpanStart,
        double SpanEnd);

    internal readonly record struct SpacingGuide(
        bool IsHorizontal,
        double Start,
        double End,
        double CrossPosition,
        double Gap);

    internal readonly record struct SnapResult(
        Rect SnappedBounds,
        bool SnappedX,
        bool SnappedY,
        IReadOnlyList<AlignmentGuide> AlignmentGuides,
        IReadOnlyList<Point> MarkerPoints,
        IReadOnlyList<SpacingGuide> SpacingGuides);

    internal static (double ThresholdX, double ThresholdY) ComputePanelThresholds(
        ScenePlane plane, Point position)
    {
        var origin = plane.Map(position);
        var x = plane.Map(new Point(position.X + 1, position.Y));
        var y = plane.Map(new Point(position.X, position.Y + 1));
        var local = new BrushEditorMatrix(x.X - origin.X, x.Y - origin.Y, y.X - origin.X, y.Y - origin.Y, 0, 0);
        return ComputePanelThresholds(local);
    }

    internal static (double ThresholdX, double ThresholdY) ComputePanelThresholds(
        BrushEditorMatrix panelToViewport,
        double screenThresholdPx = DefaultScreenSnapThresholdPx)
    {
        var scaleX = Math.Max(MinAxisScale, double.Hypot(panelToViewport.M11, panelToViewport.M12));
        var scaleY = Math.Max(MinAxisScale, double.Hypot(panelToViewport.M21, panelToViewport.M22));
        return (screenThresholdPx / scaleX, screenThresholdPx / scaleY);
    }

    internal static SnapResult SnapMove(
        Rect movingBounds,
        Rect containerBounds,
        IReadOnlyList<Rect> siblingBounds,
        double thresholdX,
        double thresholdY,
        bool snapX = true,
        bool snapY = true)
    {
        return Snap(
            movingBounds,
            containerBounds,
            siblingBounds,
            thresholdX,
            thresholdY,
            snapX ? AxisSnapMode.Move : AxisSnapMode.None,
            snapY ? AxisSnapMode.Move : AxisSnapMode.None);
    }

    internal static SnapResult SnapResize(
        Rect candidateBounds,
        Rect containerBounds,
        IReadOnlyList<Rect> siblingBounds,
        ResizeCorner corner,
        double thresholdX,
        double thresholdY)
    {
        var modeX = corner is ResizeCorner.TopLeft or ResizeCorner.BottomLeft
            ? AxisSnapMode.MinEdge
            : AxisSnapMode.MaxEdge;
        var modeY = corner is ResizeCorner.TopLeft or ResizeCorner.TopRight
            ? AxisSnapMode.MinEdge
            : AxisSnapMode.MaxEdge;
        return Snap(candidateBounds, containerBounds, siblingBounds, thresholdX, thresholdY, modeX, modeY);
    }

    internal static SnapResult Snap(
        Rect movingBounds,
        Rect containerBounds,
        IReadOnlyList<Rect> siblingBounds,
        double thresholdX,
        double thresholdY,
        AxisSnapMode modeX,
        AxisSnapMode modeY)
    {
        if (!IsValidRect(movingBounds))
        {
            return new SnapResult(movingBounds, false, false, [], [], []);
        }

        var hasContainer = IsValidRect(containerBounds) && containerBounds.Width > 0 && containerBounds.Height > 0;
        var solveX = modeX != AxisSnapMode.None && thresholdX > 0 && double.IsFinite(thresholdX)
            ? SolveAxis(movingBounds, containerBounds, hasContainer, siblingBounds, thresholdX, modeX, isHorizontalAxis: true)
            : default;
        var solveY = modeY != AxisSnapMode.None && thresholdY > 0 && double.IsFinite(thresholdY)
            ? SolveAxis(movingBounds, containerBounds, hasContainer, siblingBounds, thresholdY, modeY, isHorizontalAxis: false)
            : default;

        var snappedBounds = ApplyAxisSolves(movingBounds, modeX, solveX, modeY, solveY);
        if (!solveX.Matched && !solveY.Matched)
        {
            return new SnapResult(snappedBounds, false, false, [], [], []);
        }

        List<AlignmentGuide> guides = [];
        List<Point> markers = [];
        List<SpacingGuide> spacingGuides = [];

        if (solveX.Matched)
        {
            CollectAxisAlignmentGuides(
                snappedBounds,
                containerBounds,
                hasContainer,
                siblingBounds,
                modeX,
                isHorizontalAxis: true,
                guides,
                markers);
            if (modeX == AxisSnapMode.Move && solveX.IsSpacing)
            {
                CollectEqualSpacingGuides(snappedBounds, siblingBounds, isHorizontalAxis: true, spacingGuides);
            }
        }

        if (solveY.Matched)
        {
            CollectAxisAlignmentGuides(
                snappedBounds,
                containerBounds,
                hasContainer,
                siblingBounds,
                modeY,
                isHorizontalAxis: false,
                guides,
                markers);
            if (modeY == AxisSnapMode.Move && solveY.IsSpacing)
            {
                CollectEqualSpacingGuides(snappedBounds, siblingBounds, isHorizontalAxis: false, spacingGuides);
            }
        }

        return new SnapResult(snappedBounds, solveX.Matched, solveY.Matched, guides, markers, spacingGuides);
    }

    internal static (IReadOnlyList<CanvasGuideLine> Lines, IReadOnlyList<CanvasGuideBadge> Badges) BuildOverlayData(
        in SnapResult result,
        BrushEditorMatrix panelToViewport,
        ScenePlane? projection = null)
    {
        Point Map(Point point) => projection?.Map(point) ?? panelToViewport.Map(point);

        if (result.AlignmentGuides.Count == 0 && result.SpacingGuides.Count == 0)
        {
            return ([], []);
        }

        List<CanvasGuideLine> lines = [];
        List<CanvasGuideBadge> badges = [];

        foreach (var guide in result.AlignmentGuides)
        {
            var start = guide.IsVertical
                ? Map(new Point(guide.Position, guide.SpanStart))
                : Map(new Point(guide.SpanStart, guide.Position));
            var end = guide.IsVertical
                ? Map(new Point(guide.Position, guide.SpanEnd))
                : Map(new Point(guide.SpanEnd, guide.Position));
            if (IsFinitePoint(start) && IsFinitePoint(end))
            {
                lines.Add(new CanvasGuideLine(start.X, start.Y, end.X, end.Y));
            }
        }

        List<Point> emittedMarkers = [];
        foreach (var marker in result.MarkerPoints)
        {
            var screen = Map(marker);
            if (!IsFinitePoint(screen) || emittedMarkers.Any(existing =>
                Math.Abs(existing.X - screen.X) < 0.5 && Math.Abs(existing.Y - screen.Y) < 0.5))
            {
                continue;
            }

            emittedMarkers.Add(screen);
            lines.Add(new CanvasGuideLine(
                screen.X - CrossMarkerHalfSizePx,
                screen.Y - CrossMarkerHalfSizePx,
                screen.X + CrossMarkerHalfSizePx,
                screen.Y + CrossMarkerHalfSizePx));
            lines.Add(new CanvasGuideLine(
                screen.X - CrossMarkerHalfSizePx,
                screen.Y + CrossMarkerHalfSizePx,
                screen.X + CrossMarkerHalfSizePx,
                screen.Y - CrossMarkerHalfSizePx));
        }

        foreach (var spacing in result.SpacingGuides)
        {
            var start = spacing.IsHorizontal
                ? Map(new Point(spacing.Start, spacing.CrossPosition))
                : Map(new Point(spacing.CrossPosition, spacing.Start));
            var end = spacing.IsHorizontal
                ? Map(new Point(spacing.End, spacing.CrossPosition))
                : Map(new Point(spacing.CrossPosition, spacing.End));
            if (!IsFinitePoint(start) || !IsFinitePoint(end))
            {
                continue;
            }

            lines.Add(new CanvasGuideLine(start.X, start.Y, end.X, end.Y));
            var dx = end.X - start.X;
            var dy = end.Y - start.Y;
            var length = double.Hypot(dx, dy);
            var (nx, ny) = length > 1e-4
                ? (-dy / length * SpacingCapHalfSizePx, dx / length * SpacingCapHalfSizePx)
                : spacing.IsHorizontal
                    ? (0.0, SpacingCapHalfSizePx)
                    : (SpacingCapHalfSizePx, 0.0);

            lines.Add(new CanvasGuideLine(start.X - nx, start.Y - ny, start.X + nx, start.Y + ny));
            lines.Add(new CanvasGuideLine(end.X - nx, end.Y - ny, end.X + nx, end.Y + ny));

            var roundedGap = (int)Math.Round(spacing.Gap, MidpointRounding.AwayFromZero);
            if (roundedGap > 0)
            {
                var midX = (start.X + end.X) / 2;
                var midY = (start.Y + end.Y) / 2;
                badges.Add(new CanvasGuideBadge(
                    midX - CanvasGuideBadge.ContainerWidth / 2,
                    midY - CanvasGuideBadge.ContainerHeight / 2,
                    roundedGap.ToString(CultureInfo.InvariantCulture)));
            }
        }

        return (lines, badges);
    }

    private readonly record struct AxisSolve(bool Matched, double Delta, double AbsDelta, bool IsSpacing, double CrossDistance);

    private static AxisSolve SolveAxis(
        Rect moving,
        Rect container,
        bool hasContainer,
        IReadOnlyList<Rect> siblings,
        double threshold,
        AxisSnapMode mode,
        bool isHorizontalAxis)
    {
        var bestEdge = new AxisSolve(false, 0, double.MaxValue, false, double.MaxValue);

        if (hasContainer)
        {
            EvaluateTarget(moving, container, threshold, mode, isHorizontalAxis, isContainer: true, ref bestEdge);
        }

        for (var i = 0; i < siblings.Count; i++)
        {
            var sibling = siblings[i];
            if (!IsValidRect(sibling) || sibling.Width <= 0 || sibling.Height <= 0)
            {
                continue;
            }

            EvaluateTarget(moving, sibling, threshold, mode, isHorizontalAxis, isContainer: false, ref bestEdge);
        }

        if (mode != AxisSnapMode.Move || siblings.Count < 2)
        {
            return bestEdge;
        }

        var bestSpacing = SolveEqualSpacing(moving, siblings, threshold, isHorizontalAxis);
        if (!bestSpacing.Matched)
        {
            return bestEdge;
        }

        if (!bestEdge.Matched || bestSpacing.AbsDelta + EdgePreferenceMargin < bestEdge.AbsDelta)
        {
            return bestSpacing;
        }

        return bestEdge;
    }

    private static void EvaluateTarget(
        Rect moving,
        Rect target,
        double threshold,
        AxisSnapMode mode,
        bool isHorizontalAxis,
        bool isContainer,
        ref AxisSolve best)
    {
        var (mMin, mMax) = GetAxisSpan(moving, isHorizontalAxis);
        var mCenter = (mMin + mMax) / 2;
        var (tMin, tMax) = GetAxisSpan(target, isHorizontalAxis);
        var tCenter = (tMin + tMax) / 2;
        var crossDist = isContainer ? 0 : GetPerpendicularGap(moving, target, isHorizontalAxis);

        switch (mode)
        {
            case AxisSnapMode.Move:
                ConsiderCandidate(tMin - mMin, threshold, crossDist, ref best);
                ConsiderCandidate(tMax - mMax, threshold, crossDist, ref best);
                ConsiderCandidate(tCenter - mCenter, threshold, crossDist, ref best);
                ConsiderCandidate(tMax - mMin, threshold, crossDist, ref best);
                ConsiderCandidate(tMin - mMax, threshold, crossDist, ref best);
                break;

            case AxisSnapMode.MinEdge:
                ConsiderResizeCandidate(tMin - mMin, mMax - (mMin + (tMin - mMin)), threshold, crossDist, ref best);
                ConsiderResizeCandidate(tCenter - mMin, mMax - tCenter, threshold, crossDist, ref best);
                ConsiderResizeCandidate(tMax - mMin, mMax - tMax, threshold, crossDist, ref best);
                break;

            case AxisSnapMode.MaxEdge:
                ConsiderResizeCandidate(tMin - mMax, tMin - mMin, threshold, crossDist, ref best);
                ConsiderResizeCandidate(tCenter - mMax, tCenter - mMin, threshold, crossDist, ref best);
                ConsiderResizeCandidate(tMax - mMax, tMax - mMin, threshold, crossDist, ref best);
                break;
        }
    }

    private static void ConsiderResizeCandidate(
        double delta,
        double resultingSize,
        double threshold,
        double crossDistance,
        ref AxisSolve best)
    {
        if (resultingSize < MinResizeSize)
        {
            return;
        }

        ConsiderCandidate(delta, threshold, crossDistance, ref best);
    }

    private static void ConsiderCandidate(double delta, double threshold, double crossDistance, ref AxisSolve best)
    {
        var abs = Math.Abs(delta);
        if (abs > threshold)
        {
            return;
        }

        if (!best.Matched
            || abs < best.AbsDelta - 1e-4
            || (Math.Abs(abs - best.AbsDelta) <= 1e-4 && crossDistance < best.CrossDistance))
        {
            best = new AxisSolve(true, delta, abs, IsSpacing: false, crossDistance);
        }
    }

    private static AxisSolve SolveEqualSpacing(
        Rect moving,
        IReadOnlyList<Rect> siblings,
        double threshold,
        bool isHorizontalAxis)
    {
        var overlapping = GetPerpendicularOverlappingSiblings(moving, siblings, isHorizontalAxis);
        if (overlapping.Count < 2)
        {
            return default;
        }

        var (mMin, mMax) = GetAxisSpan(moving, isHorizontalAxis);
        var mLen = mMax - mMin;
        var best = new AxisSolve(false, 0, double.MaxValue, IsSpacing: true, 0);

        // 1. 居中于左右（或上下）两个最近同级组件之间。
        Rect? nearestBefore = null;
        var bestBeforeMax = double.NegativeInfinity;
        Rect? nearestAfter = null;
        var bestAfterMin = double.PositiveInfinity;

        foreach (var sibling in overlapping)
        {
            var (sMin, sMax) = GetAxisSpan(sibling, isHorizontalAxis);
            if (sMax <= mMin + threshold && sMax > bestBeforeMax)
            {
                bestBeforeMax = sMax;
                nearestBefore = sibling;
            }

            if (sMin >= mMax - threshold && sMin < bestAfterMin)
            {
                bestAfterMin = sMin;
                nearestAfter = sibling;
            }
        }

        if (nearestBefore.HasValue && nearestAfter.HasValue && bestAfterMin - bestBeforeMax >= mLen)
        {
            var idealMin = (bestBeforeMax + bestAfterMin - mLen) / 2;
            var delta = idealMin - mMin;
            var abs = Math.Abs(delta);
            if (abs <= threshold && abs < best.AbsDelta)
            {
                best = new AxisSolve(true, delta, abs, IsSpacing: true, 0);
            }
        }

        // 2. 延续相邻组件对的既有间距（A -> B -> Moving 或 Moving -> A -> B）。
        for (var i = 0; i < overlapping.Count - 1; i++)
        {
            var first = overlapping[i];
            var second = overlapping[i + 1];
            var (firstMin, firstMax) = GetAxisSpan(first, isHorizontalAxis);
            var (secondMin, secondMax) = GetAxisSpan(second, isHorizontalAxis);
            var gap = secondMin - firstMax;
            if (gap < 0)
            {
                continue;
            }

            // A -> B -> Moving
            var idealRightMin = secondMax + gap;
            var rightDelta = idealRightMin - mMin;
            if (Math.Abs(rightDelta) <= threshold && Math.Abs(rightDelta) < best.AbsDelta)
            {
                best = new AxisSolve(true, rightDelta, Math.Abs(rightDelta), IsSpacing: true, 0);
            }

            // Moving -> A -> B
            var idealLeftMin = firstMin - gap - mLen;
            var leftDelta = idealLeftMin - mMin;
            if (Math.Abs(leftDelta) <= threshold && Math.Abs(leftDelta) < best.AbsDelta)
            {
                best = new AxisSolve(true, leftDelta, Math.Abs(leftDelta), IsSpacing: true, 0);
            }
        }

        return best;
    }

    private static Rect ApplyAxisSolves(
        Rect moving,
        AxisSnapMode modeX,
        AxisSolve solveX,
        AxisSnapMode modeY,
        AxisSolve solveY)
    {
        var left = moving.X;
        var right = moving.X + moving.Width;
        var top = moving.Y;
        var bottom = moving.Y + moving.Height;

        if (solveX.Matched)
        {
            switch (modeX)
            {
                case AxisSnapMode.Move:
                    left += solveX.Delta;
                    right += solveX.Delta;
                    break;
                case AxisSnapMode.MinEdge:
                    left += solveX.Delta;
                    break;
                case AxisSnapMode.MaxEdge:
                    right += solveX.Delta;
                    break;
            }
        }

        if (solveY.Matched)
        {
            switch (modeY)
            {
                case AxisSnapMode.Move:
                    top += solveY.Delta;
                    bottom += solveY.Delta;
                    break;
                case AxisSnapMode.MinEdge:
                    top += solveY.Delta;
                    break;
                case AxisSnapMode.MaxEdge:
                    bottom += solveY.Delta;
                    break;
            }
        }

        return new Rect(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
    }

    private static void CollectAxisAlignmentGuides(
        Rect snapped,
        Rect container,
        bool hasContainer,
        IReadOnlyList<Rect> siblings,
        AxisSnapMode mode,
        bool isHorizontalAxis,
        List<AlignmentGuide> guides,
        List<Point> markers)
    {
        // 按对齐坐标位置聚合多目标命中，避免重叠绘制多条同位参考线。
        List<(double Position, double SpanStart, double SpanEnd)> merged = [];

        if (hasContainer)
        {
            CollectTargetMatches(snapped, container, mode, isHorizontalAxis, isContainer: true, merged, markers);
        }

        for (var i = 0; i < siblings.Count; i++)
        {
            var sibling = siblings[i];
            if (!IsValidRect(sibling) || sibling.Width <= 0 || sibling.Height <= 0)
            {
                continue;
            }

            CollectTargetMatches(snapped, sibling, mode, isHorizontalAxis, isContainer: false, merged, markers);
        }

        foreach (var entry in merged)
        {
            guides.Add(new AlignmentGuide(
                IsVertical: isHorizontalAxis,
                Position: entry.Position,
                SpanStart: entry.SpanStart,
                SpanEnd: entry.SpanEnd));
        }
    }

    private static void CollectTargetMatches(
        Rect snapped,
        Rect target,
        AxisSnapMode mode,
        bool isHorizontalAxis,
        bool isContainer,
        List<(double Position, double SpanStart, double SpanEnd)> merged,
        List<Point> markers)
    {
        var (sMin, sMax) = GetAxisSpan(snapped, isHorizontalAxis);
        var sCenter = (sMin + sMax) / 2;
        var (tMin, tMax) = GetAxisSpan(target, isHorizontalAxis);
        var tCenter = (tMin + tMax) / 2;

        var (sCrossMin, sCrossMax) = GetAxisSpan(snapped, !isHorizontalAxis);
        var (tCrossMin, tCrossMax) = GetAxisSpan(target, !isHorizontalAxis);
        var spanStart = Math.Min(sCrossMin, tCrossMin);
        var spanEnd = Math.Max(sCrossMax, tCrossMax);

        if (mode == AxisSnapMode.Move)
        {
            var matchedMin = CheckMatch(sMin, tMin, isCenter: false);
            var matchedMax = CheckMatch(sMax, tMax, isCenter: false);
            if (!(matchedMin && matchedMax))
            {
                CheckMatch(sCenter, tCenter, isCenter: true);
            }

            CheckMatch(sMin, tMax, isCenter: false);
            CheckMatch(sMax, tMin, isCenter: false);
        }
        else if (mode == AxisSnapMode.MinEdge)
        {
            CheckMatch(sMin, tMin, isCenter: false);
            CheckMatch(sMin, tCenter, isCenter: true);
            CheckMatch(sMin, tMax, isCenter: false);
        }
        else if (mode == AxisSnapMode.MaxEdge)
        {
            CheckMatch(sMax, tMin, isCenter: false);
            CheckMatch(sMax, tCenter, isCenter: true);
            CheckMatch(sMax, tMax, isCenter: false);
        }

        bool CheckMatch(double movingValue, double targetValue, bool isCenter)
        {
            if (Math.Abs(movingValue - targetValue) > MatchTolerance)
            {
                return false;
            }

            MergeGuide(merged, targetValue, spanStart, spanEnd);
            if (!isContainer)
            {
                if (isCenter)
                {
                    AddMarker(markers, isHorizontalAxis, targetValue, (sCrossMin + sCrossMax) / 2);
                    AddMarker(markers, isHorizontalAxis, targetValue, (tCrossMin + tCrossMax) / 2);
                }
                else
                {
                    AddMarker(markers, isHorizontalAxis, targetValue, sCrossMin);
                    AddMarker(markers, isHorizontalAxis, targetValue, sCrossMax);
                    AddMarker(markers, isHorizontalAxis, targetValue, tCrossMin);
                    AddMarker(markers, isHorizontalAxis, targetValue, tCrossMax);
                }
            }

            return true;
        }
    }

    private static void MergeGuide(
        List<(double Position, double SpanStart, double SpanEnd)> merged,
        double position,
        double spanStart,
        double spanEnd)
    {
        for (var i = 0; i < merged.Count; i++)
        {
            if (Math.Abs(merged[i].Position - position) <= MatchTolerance)
            {
                merged[i] = (
                    merged[i].Position,
                    Math.Min(merged[i].SpanStart, spanStart),
                    Math.Max(merged[i].SpanEnd, spanEnd));
                return;
            }
        }

        merged.Add((position, spanStart, spanEnd));
    }

    private static void AddMarker(List<Point> markers, bool isHorizontalAxis, double axisPos, double crossPos)
    {
        var point = isHorizontalAxis ? new Point(axisPos, crossPos) : new Point(crossPos, axisPos);
        markers.Add(point);
    }

    private static void CollectEqualSpacingGuides(
        Rect snapped,
        IReadOnlyList<Rect> siblings,
        bool isHorizontalAxis,
        List<SpacingGuide> spacingGuides)
    {
        var overlapping = GetPerpendicularOverlappingSiblings(snapped, siblings, isHorizontalAxis);
        if (overlapping.Count < 2)
        {
            return;
        }

        var (sMin, sMax) = GetAxisSpan(snapped, isHorizontalAxis);

        // 1. 双侧等距居中
        Rect? nearestBefore = null;
        var bestBeforeMax = double.NegativeInfinity;
        Rect? nearestAfter = null;
        var bestAfterMin = double.PositiveInfinity;

        foreach (var sibling in overlapping)
        {
            var (sibMin, sibMax) = GetAxisSpan(sibling, isHorizontalAxis);
            if (sibMax <= sMin + MatchTolerance && sibMax > bestBeforeMax)
            {
                bestBeforeMax = sibMax;
                nearestBefore = sibling;
            }

            if (sibMin >= sMax - MatchTolerance && sibMin < bestAfterMin)
            {
                bestAfterMin = sibMin;
                nearestAfter = sibling;
            }
        }

        if (nearestBefore is { } before && nearestAfter is { } after)
        {
            var gapBefore = sMin - bestBeforeMax;
            var gapAfter = bestAfterMin - sMax;
            if (gapBefore >= -MatchTolerance && gapAfter >= -MatchTolerance
                && Math.Abs(gapBefore - gapAfter) <= MatchTolerance)
            {
                var gap = Math.Max(0, (gapBefore + gapAfter) / 2);
                AddSpacingSegment(spacingGuides, isHorizontalAxis, before, snapped, bestBeforeMax, sMin, gap);
                AddSpacingSegment(spacingGuides, isHorizontalAxis, snapped, after, sMax, bestAfterMin, gap);
                return;
            }
        }

        // 2. 延续相邻等距
        for (var i = 0; i < overlapping.Count - 1; i++)
        {
            var first = overlapping[i];
            var second = overlapping[i + 1];
            var (firstMin, firstMax) = GetAxisSpan(first, isHorizontalAxis);
            var (secondMin, secondMax) = GetAxisSpan(second, isHorizontalAxis);
            var pairGap = secondMin - firstMax;
            if (pairGap < -MatchTolerance)
            {
                continue;
            }

            // A -> B -> Snapped
            var rightGap = sMin - secondMax;
            if (rightGap >= -MatchTolerance && Math.Abs(rightGap - pairGap) <= MatchTolerance)
            {
                var gap = Math.Max(0, pairGap);
                AddSpacingSegment(spacingGuides, isHorizontalAxis, first, second, firstMax, secondMin, gap);
                AddSpacingSegment(spacingGuides, isHorizontalAxis, second, snapped, secondMax, sMin, gap);
                return;
            }

            // Snapped -> A -> B
            var leftGap = firstMin - sMax;
            if (leftGap >= -MatchTolerance && Math.Abs(leftGap - pairGap) <= MatchTolerance)
            {
                var gap = Math.Max(0, pairGap);
                AddSpacingSegment(spacingGuides, isHorizontalAxis, snapped, first, sMax, firstMin, gap);
                AddSpacingSegment(spacingGuides, isHorizontalAxis, first, second, firstMax, secondMin, gap);
                return;
            }
        }
    }

    private static void AddSpacingSegment(
        List<SpacingGuide> spacingGuides,
        bool isHorizontalAxis,
        Rect first,
        Rect second,
        double start,
        double end,
        double gap)
    {
        if (end < start)
        {
            return;
        }

        var (firstCrossMin, firstCrossMax) = GetAxisSpan(first, !isHorizontalAxis);
        var (secondCrossMin, secondCrossMax) = GetAxisSpan(second, !isHorizontalAxis);
        var overlapStart = Math.Max(firstCrossMin, secondCrossMin);
        var overlapEnd = Math.Min(firstCrossMax, secondCrossMax);
        var crossPos = overlapEnd >= overlapStart
            ? (overlapStart + overlapEnd) / 2
            : (firstCrossMin + firstCrossMax + secondCrossMin + secondCrossMax) / 4;

        spacingGuides.Add(new SpacingGuide(isHorizontalAxis, start, end, crossPos, gap));
    }

    private static List<Rect> GetPerpendicularOverlappingSiblings(
        Rect reference,
        IReadOnlyList<Rect> siblings,
        bool isHorizontalAxis)
    {
        var (refCrossMin, refCrossMax) = GetAxisSpan(reference, !isHorizontalAxis);
        List<Rect> result = [];
        for (var i = 0; i < siblings.Count; i++)
        {
            var sibling = siblings[i];
            if (!IsValidRect(sibling) || sibling.Width <= 0 || sibling.Height <= 0)
            {
                continue;
            }

            var (crossMin, crossMax) = GetAxisSpan(sibling, !isHorizontalAxis);
            if (crossMax > refCrossMin && crossMin < refCrossMax)
            {
                result.Add(sibling);
            }
        }

        result.Sort((a, b) => GetAxisSpan(a, isHorizontalAxis).Min.CompareTo(GetAxisSpan(b, isHorizontalAxis).Min));
        return result;
    }

    private static (double Min, double Max) GetAxisSpan(Rect rect, bool isHorizontalAxis)
        => isHorizontalAxis ? (rect.X, rect.X + rect.Width) : (rect.Y, rect.Y + rect.Height);

    private static double GetPerpendicularGap(Rect a, Rect b, bool isHorizontalAxis)
    {
        var (aMin, aMax) = GetAxisSpan(a, !isHorizontalAxis);
        var (bMin, bMax) = GetAxisSpan(b, !isHorizontalAxis);
        if (aMax < bMin)
        {
            return bMin - aMax;
        }

        if (bMax < aMin)
        {
            return aMin - bMax;
        }

        return 0;
    }

    private static bool IsValidRect(Rect rect)
        => double.IsFinite(rect.X)
            && double.IsFinite(rect.Y)
            && double.IsFinite(rect.Width)
            && double.IsFinite(rect.Height)
            && rect.Width >= 0
            && rect.Height >= 0;

    private static bool IsFinitePoint(Point point)
        => double.IsFinite(point.X) && double.IsFinite(point.Y);
}
