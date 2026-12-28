using OhMyLockScreen.Models.Features.Layout;
using OhMyLockScreen.Services.Scene;
using OhMyLockScreen.Shared.Helpers.UI;
using Windows.Foundation;
using Windows.UI.Xaml;

internal static class AlignmentSnappingTests
{
    internal static void Run(Action<string, Action> run)
    {
        run("Move snaps to parent container edges and exact center including half-pixel centering", () =>
        {
            var container = new Rect(0, 0, 1920, 1080);

            // 靠近左边缘与上边缘
            var nearTopLeft = SceneAlignmentSnapping.SnapMove(
                new Rect(3, 4, 200, 100),
                container,
                [],
                thresholdX: 5,
                thresholdY: 5);
            Check(nearTopLeft.SnappedX && nearTopLeft.SnappedY, "Expected snap on both axes.");
            Check(Close(nearTopLeft.SnappedBounds.X, 0) && Close(nearTopLeft.SnappedBounds.Y, 0),
                $"Expected (0, 0), got ({nearTopLeft.SnappedBounds.X}, {nearTopLeft.SnappedBounds.Y}).");
            Check(nearTopLeft.AlignmentGuides.Count == 2,
                $"Expected 2 container guides, got {nearTopLeft.AlignmentGuides.Count}.");

            // 奇数宽度的组件居中于 1920 宽容器 -> 909.5，与 ApplyBounds 配合产生零 Margin 居中
            var nearCenter = SceneAlignmentSnapping.SnapMove(
                new Rect(912, 492, 101, 100),
                container,
                [],
                thresholdX: 5,
                thresholdY: 5);
            Check(Close(nearCenter.SnappedBounds.X, 909.5) && Close(nearCenter.SnappedBounds.Y, 490),
                $"Expected center (909.5, 490), got ({nearCenter.SnappedBounds.X}, {nearCenter.SnappedBounds.Y}).");

            var layout = new LayoutFeatureSettings { IsAutoAlignment = true };
            SceneLayoutEditing.ApplyBounds(
                layout,
                nearCenter.SnappedBounds.X,
                nearCenter.SnappedBounds.Y,
                nearCenter.SnappedBounds.Width,
                nearCenter.SnappedBounds.Height,
                container.Width,
                container.Height,
                resize: false,
                canvas: false,
                autoAlignment: true);
            Check(layout.HorizontalAlignment == HorizontalAlignment.Center
                && layout.VerticalAlignment == VerticalAlignment.Center
                && layout.Margin == new Thickness(0),
                $"Expected centered zero margin, got {layout.HorizontalAlignment}/{layout.VerticalAlignment} margin={layout.Margin}.");
        });

        run("Move snaps to sibling edges, touching seams, and centers with marker points", () =>
        {
            var container = new Rect(0, 0, 1000, 800);
            var sibling = new Rect(200, 150, 120, 80); // Right=320, CenterX=260, Bottom=230, CenterY=190

            // 左边缘贴合兄弟右边缘 (Left -> Right=320)，顶边缘对齐兄弟顶边缘 (Top -> Top=150)
            var touching = SceneAlignmentSnapping.SnapMove(
                new Rect(323, 148, 100, 60),
                container,
                [sibling],
                thresholdX: 5,
                thresholdY: 5);
            Check(Close(touching.SnappedBounds.X, 320) && Close(touching.SnappedBounds.Y, 150),
                $"Expected (320, 150), got ({touching.SnappedBounds.X}, {touching.SnappedBounds.Y}).");
            Check(touching.AlignmentGuides.Count == 2,
                $"Expected 2 alignment guides, got {touching.AlignmentGuides.Count}.");
            Check(touching.MarkerPoints.Count > 0, "Expected endpoint markers for sibling alignment.");

            // 水平中线对齐兄弟中线 (CenterX=260 -> X=210)
            var centered = SceneAlignmentSnapping.SnapMove(
                new Rect(213, 400, 100, 60),
                container,
                [sibling],
                thresholdX: 5,
                thresholdY: 5);
            Check(centered.SnappedX && !centered.SnappedY && Close(centered.SnappedBounds.X, 210),
                $"Expected CenterX snap to 210, got ({centered.SnappedBounds.X}, snappedY={centered.SnappedY}).");
        });

        run("Move snaps to equal spacing between two siblings and emits spacing badges", () =>
        {
            var container = new Rect(0, 0, 1200, 800);
            var leftSibling = new Rect(100, 200, 100, 80);  // Right = 200
            var rightSibling = new Rect(440, 200, 100, 80); // Left = 440, available = 240
            // 宽 100 的组件居中于两者之间时 X = 270，左右间距均为 70
            var result = SceneAlignmentSnapping.SnapMove(
                new Rect(273, 215, 100, 80),
                container,
                [leftSibling, rightSibling],
                thresholdX: 5,
                thresholdY: 5);

            Check(result.SnappedX && Close(result.SnappedBounds.X, 270),
                $"Expected equal-spacing center snap to X=270, got X={result.SnappedBounds.X}.");
            Check(result.SpacingGuides.Count == 2,
                $"Expected 2 equal-spacing segments, got {result.SpacingGuides.Count}.");
            Check(result.SpacingGuides.All(g => g.IsHorizontal && Close(g.Gap, 70)),
                "Expected both horizontal spacing segments to report gap=70.");

            var (lines, badges) = SceneAlignmentSnapping.BuildOverlayData(result, BrushEditorMatrix.Identity);
            Check(badges.Count == 2 && badges.All(b => b.Label == "70"),
                $"Expected two '70' badges, got {string.Join(",", badges.Select(b => b.Label))}.");
            Check(lines.Count >= 6, $"Expected spacing lines and end caps, got {lines.Count} lines.");
        });

        run("Move continues adjacent sibling pair spacing only when perpendicularly overlapping", () =>
        {
            var container = new Rect(0, 0, 1200, 800);
            var first = new Rect(100, 100, 80, 60);  // Right = 180
            var second = new Rect(220, 100, 80, 60); // Left = 220 (gap = 40), Right = 300
            // 延续右侧等距：ideal X = 300 + 40 = 340
            var overlapping = SceneAlignmentSnapping.SnapMove(
                new Rect(343, 120, 80, 60),
                container,
                [first, second],
                thresholdX: 5,
                thresholdY: 5);
            Check(overlapping.SnappedX && Close(overlapping.SnappedBounds.X, 340),
                $"Expected continued spacing snap to X=340, got X={overlapping.SnappedBounds.X}.");
            Check(overlapping.SpacingGuides.Count == 2 && overlapping.SpacingGuides.All(g => Close(g.Gap, 40)),
                "Expected two spacing guides with gap=40.");

            // 垂直方向无投影重叠（Y=500）时不应触发等距吸附
            var nonOverlapping = SceneAlignmentSnapping.SnapMove(
                new Rect(343, 500, 80, 60),
                container,
                [first, second],
                thresholdX: 5,
                thresholdY: 5);
            Check(!nonOverlapping.SnappedX && nonOverlapping.SpacingGuides.Count == 0,
                "Expected no equal-spacing snap when perpendicular projections do not overlap.");
        });

        run("Simultaneous multi-target alignment merges guides and spans all matched siblings", () =>
        {
            var container = new Rect(0, 0, 1000, 800);
            var topAligned = new Rect(100, 50, 100, 50);   // Left=100, Right=200
            var bottomAligned = new Rect(200, 400, 80, 60); // Left=200 (touches Right=200 of moving!)
            var result = SceneAlignmentSnapping.SnapMove(
                new Rect(102, 220, 100, 60),
                container,
                [topAligned, bottomAligned],
                thresholdX: 5,
                thresholdY: 5);

            Check(Close(result.SnappedBounds.X, 100), $"Expected X=100, got {result.SnappedBounds.X}.");
            // 应同时命中 X=100（左对齐 topAligned）与 X=200（右对齐 topAligned 且贴合 bottomAligned）
            Check(result.AlignmentGuides.Count == 2,
                $"Expected 2 simultaneous vertical guides (X=100 and X=200), got {result.AlignmentGuides.Count}.");
            var rightGuide = result.AlignmentGuides.First(g => Close(g.Position, 200));
            Check(Close(rightGuide.SpanStart, 50) && Close(rightGuide.SpanEnd, 460),
                $"Expected merged guide at X=200 spanning 50..460, got {rightGuide.SpanStart}..{rightGuide.SpanEnd}.");
        });

        run("Resize snaps active edges and enforces minimum size", () =>
        {
            var container = new Rect(0, 0, 1000, 800);
            var sibling = new Rect(300, 400, 120, 100); // Left=300, Right=420, Top=400, Bottom=500

            // 右下角调整尺寸：Right 靠近 sibling.Right(420)，Bottom 靠近 sibling.Top(400)
            var resized = SceneAlignmentSnapping.SnapResize(
                new Rect(100, 100, 317, 298), // Right=417, Bottom=398
                container,
                [sibling],
                ResizeCorner.BottomRight,
                thresholdX: 5,
                thresholdY: 5);
            Check(resized.SnappedX && resized.SnappedY, "Expected resize snap on both axes.");
            Check(Close(resized.SnappedBounds.X, 100) && Close(resized.SnappedBounds.Y, 100),
                "Expected top-left anchor to remain fixed.");
            Check(Close(resized.SnappedBounds.X + resized.SnappedBounds.Width, 420)
                && Close(resized.SnappedBounds.Y + resized.SnappedBounds.Height, 400),
                $"Expected resized bottom-right (420, 400), got ({resized.SnappedBounds.X + resized.SnappedBounds.Width}, {resized.SnappedBounds.Y + resized.SnappedBounds.Height}).");

            // 若吸附会导致尺寸小于 MinResizeSize(8)，应拒绝吸附
            var tooSmallTarget = new Rect(104, 104, 50, 50);
            var clamped = SceneAlignmentSnapping.SnapResize(
                new Rect(100, 100, 8, 8),
                container,
                [tooSmallTarget],
                ResizeCorner.BottomRight,
                thresholdX: 5,
                thresholdY: 5);
            Check(clamped.SnappedBounds.Width >= SceneAlignmentSnapping.MinResizeSize
                && clamped.SnappedBounds.Height >= SceneAlignmentSnapping.MinResizeSize,
                "Resize snap must not shrink element below MinResizeSize.");
        });

        run("Axis lock and viewport zoom scaling compute consistent thresholds and overlay coordinates", () =>
        {
            // 200% 缩放 + 平移 (50, 30)：屏幕 5px 对应面板 2.5px
            var panelToViewport = new BrushEditorMatrix(2, 0, 0, 2, 50, 30);
            var (tx, ty) = SceneAlignmentSnapping.ComputePanelThresholds(panelToViewport, 5.0);
            Check(Close(tx, 2.5) && Close(ty, 2.5), $"Expected panel thresholds (2.5, 2.5), got ({tx}, {ty}).");

            // 锁定 Y 轴（Shift 水平拖动）时，仅 X 轴吸附，Y 轴不吸附
            var container = new Rect(0, 0, 1000, 800);
            var lockedY = SceneAlignmentSnapping.SnapMove(
                new Rect(2, 2, 100, 100),
                container,
                [],
                tx,
                ty,
                snapX: true,
                snapY: false);
            Check(lockedY.SnappedX && !lockedY.SnappedY, "Expected X snapped and Y untouched.");
            Check(Close(lockedY.SnappedBounds.X, 0) && Close(lockedY.SnappedBounds.Y, 2),
                $"Expected (0, 2), got ({lockedY.SnappedBounds.X}, {lockedY.SnappedBounds.Y}).");

            var (lines, _) = SceneAlignmentSnapping.BuildOverlayData(lockedY, panelToViewport);
            Check(lines.Count == 1, $"Expected 1 screen guide line, got {lines.Count}.");
            Check(Close(lines[0].X1, 50) && Close(lines[0].Y1, 30) && Close(lines[0].X2, 50) && Close(lines[0].Y2, 1630),
                $"Expected transformed guide (50,30)->(50,1630), got ({lines[0].X1},{lines[0].Y1})->({lines[0].X2},{lines[0].Y2}).");

            var tilted = new Transform3DFeatureSettings { RotationX = 35, RotationY = 12 };
            var projection = new ScenePlane(SceneProjection.Create(tilted, 1000, 800));
            var (projected, _) = SceneAlignmentSnapping.BuildOverlayData(lockedY, panelToViewport, projection);
            var start = projection.Map(new Point(0, 0));
            var end = projection.Map(new Point(0, 800));
            Check(projected.Count == 1 && Close(projected[0].X1, start.X) && Close(projected[0].Y1, start.Y)
                && Close(projected[0].X2, end.X) && Close(projected[0].Y2, end.Y),
                "Alignment guides must follow the parent plane exactly once.");
        });
    }

    private static bool Close(double a, double b) => Math.Abs(a - b) <= 1e-4;

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
