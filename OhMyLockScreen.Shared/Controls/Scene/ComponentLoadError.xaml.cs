using System.Diagnostics;
using System.Numerics;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace OhMyLockScreen.Shared.Controls.Scene;

public sealed partial class ComponentLoadError : UserControl
{
    private readonly Stopwatch _clock = new();
    private readonly GlyphOutline _outline = new();

    public ComponentLoadError()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        if (new UISettings().AnimationsEnabled)
        {
            FindName(nameof(Headline));
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        if (!IsLoaded && Headline != null)
        {
            _clock.Reset();
            TitleText.Opacity = 1;
            UnloadObject(Headline);
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        // 自动布局只申请设计尺寸，父级分配更大空间时仍允许 Viewbox 放大。
        return base.MeasureOverride(new Size(
            Math.Min(availableSize.Width, DesignBounds.Width),
            Math.Min(availableSize.Height, 136)));
    }

    private void DrawHeadline(CanvasControl sender, CanvasDrawEventArgs args)
    {
        if (!IsLoaded)
        {
            return;
        }

        if (_outline.Contours.Count == 0)
        {
            _outline.Initialize(sender, TitleText);
        }

        DrawExtrusion(sender, args, (float)(_clock.Elapsed.TotalSeconds % 4 * Math.Tau / 4));
        if (!_clock.IsRunning)
        {
            // 首帧绘制完成前保留静态字形，避免设备初始化期间出现空白。
            TitleText.Opacity = 0;
            _clock.Start();
        }
        sender.Invalidate();
    }

    private void DrawExtrusion(CanvasControl sender, CanvasDrawEventArgs args, float angle)
    {
        const float halfDepth = 7;
        const float cameraDistance = 1000;
        var (sin, cos) = MathF.SinCos(angle);
        var depth = MathF.CopySign(halfDepth, cos);
        var center = new Vector2((float)sender.Size.Width, (float)(sender.Size.Height - TitleText.Margin.Bottom)) / 2;

        Vector2 Project(Vector2 point, float z)
        {
            var x = point.X * cos + z * sin;
            var distance = cameraDistance + point.X * sin - z * cos;
            return center + new Vector2(x, point.Y) * (cameraDistance / distance);
        }

        using var face = new CanvasPathBuilder(sender);
        using var sides = new CanvasPathBuilder(sender);
        sides.SetFilledRegionDetermination(CanvasFilledRegionDetermination.Winding);
        foreach (var contour in _outline.Contours)
        {
            var near = Project(contour[^1], depth);
            var far = Project(contour[^1], -depth);
            face.BeginFigure(near);
            foreach (var point in contour)
            {
                var nextNear = Project(point, depth);
                var nextFar = Project(point, -depth);
                face.AddLine(nextNear);

                // 连接前后轮廓，同向填充所有侧面，重叠处不会镂空。
                var edge = nextNear - near;
                var offset = far - near;
                var clockwise = edge.X * offset.Y > edge.Y * offset.X;
                sides.BeginFigure(near);
                sides.AddLine(clockwise ? nextNear : far);
                sides.AddLine(nextFar);
                sides.AddLine(clockwise ? far : nextNear);
                sides.EndFigure(CanvasFigureLoop.Closed);
                near = nextNear;
                far = nextFar;
            }
            face.EndFigure(CanvasFigureLoop.Closed);
        }

        using var walls = CanvasGeometry.CreatePath(sides);
        args.DrawingSession.FillGeometry(walls, Color.FromArgb(255, 157, 7, 14));
        if (MathF.Abs(cos) * cameraDistance > halfDepth)
        {
            using var surface = CanvasGeometry.CreatePath(face);
            args.DrawingSession.FillGeometry(surface, ((SolidColorBrush)TitleText.Foreground).Color);
        }
    }

    private sealed partial class GlyphOutline : ICanvasPathReceiver
    {
        private Vector2 _center;
        public List<List<Vector2>> Contours { get; } = [];

        public void Initialize(CanvasControl canvas, TextBlock title)
        {
            using var format = new CanvasTextFormat
            {
                FontFamily = title.FontFamily.Source,
                FontWeight = title.FontWeight,
                FontSize = (float)title.FontSize,
                WordWrapping = CanvasWordWrapping.NoWrap
            };
            using var layout = new CanvasTextLayout(canvas, title.Text, format, (float)canvas.Size.Width, (float)canvas.Size.Height);
            using var geometry = CanvasGeometry.CreateText(layout);
            var bounds = geometry.ComputeBounds();
            _center = new Vector2((float)(bounds.X + bounds.Width / 2), (float)(bounds.Y + bounds.Height / 2));
            using var lines = geometry.Simplify(CanvasGeometrySimplification.Lines, Matrix3x2.Identity, 0.15f);
            lines.SendPathTo(this);
        }

        public void BeginFigure(Vector2 startPoint, CanvasFigureFill figureFill) => Contours.Add([startPoint - _center]);
        public void AddLine(Vector2 endPoint) => Contours[^1].Add(endPoint - _center);
        public void EndFigure(CanvasFigureLoop figureLoop) { }
        public void SetFilledRegionDetermination(CanvasFilledRegionDetermination filledRegionDetermination) { }
        public void SetSegmentOptions(CanvasFigureSegmentOptions figureSegmentOptions) { }

        // Simplify(Lines) 已将所有曲线展平。
        public void AddArc(Vector2 endPoint, float radiusX, float radiusY, float rotationAngle,
            CanvasSweepDirection sweepDirection, CanvasArcSize arcSize) => throw new NotSupportedException();
        public void AddCubicBezier(Vector2 controlPoint1, Vector2 controlPoint2, Vector2 endPoint) =>
            throw new NotSupportedException();
        public void AddQuadraticBezier(Vector2 controlPoint, Vector2 endPoint) => throw new NotSupportedException();
    }
}
