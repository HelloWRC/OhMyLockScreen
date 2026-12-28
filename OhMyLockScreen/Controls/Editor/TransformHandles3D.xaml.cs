using System.Numerics;
using OhMyLockScreen.Services.Scene;
using Windows.Foundation;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Automation;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Shapes;

namespace OhMyLockScreen.Controls.Editor;

public sealed partial class TransformHandles3D : UserControl
{
    internal TransformHandleLayout Layout { get; private set; }

    public TransformHandles3D()
    {
        InitializeComponent();
    }

    internal void Update(TransformHandleLayout layout)
    {
        if (Layout == layout)
        {
            return;
        }

        Layout = layout;
        Opacity = layout.Mode == TransformHandleMode.None ? 0 : 1;
        IsHitTestVisible = layout.Mode != TransformHandleMode.None;
        if (!IsHitTestVisible)
        {
            return;
        }

        Canvas.SetLeft(this, layout.Origin.X - Width / 2);
        Canvas.SetTop(this, layout.Origin.Y - Height / 2);
        var x = PositionLabel(layout.X, 0);
        var y = PositionLabel(layout.Y, 1, x);
        var z = PositionLabel(layout.Z, 2, x, y);
        DrawAxis(TransformAxis.X, OutlineX, StrokeX, HitX, LabelX, x);
        DrawAxis(TransformAxis.Y, OutlineY, StrokeY, HitY, LabelY, y);
        DrawAxis(TransformAxis.Z, OutlineZ, StrokeZ, HitZ, LabelZ, z);
    }

    private Vector2 PositionLabel(AxisGuide guide, int count, Vector2 first = default, Vector2 second = default)
    {
        bool Overlaps(Vector2 position) =>
            count > 0 && Vector2.DistanceSquared(position, first) < 26 * 26 ||
            count > 1 && Vector2.DistanceSquared(position, second) < 26 * 26;

        if (Layout.Mode == TransformHandleMode.Rotate)
        {
            var best = Vector2.Zero;
            for (var i = 0; i < 48; i++)
            {
                var candidate = guide.At(i * Math.Tau / 48);
                if (!Overlaps(candidate) && candidate.LengthSquared() > best.LengthSquared() + 1)
                {
                    best = candidate;
                }
            }

            return best;
        }

        if (guide.EndOn)
        {
            return Vector2.Zero;
        }

        var label = guide.Tip + guide.Direction * 16;
        if (Overlaps(label))
        {
            // 共线时仅错开标签，轴线保留真实投影方向。
            var side = new Vector2(-guide.Direction.Y, guide.Direction.X) * 28;
            label += Overlaps(label + side) ? -side : side;
        }

        return label;
    }

    private void DrawAxis(TransformAxis axis, Polyline outline, Polyline stroke, Polyline hit, Border label, Vector2 caption)
    {
        var guide = Layout[axis];
        var origin = new Vector2((float)Width / 2, (float)Height / 2);
        // UWP 的 PointCollection 只能挂到一个形状上。
        var borderPoints = new PointCollection();
        var strokePoints = new PointCollection();
        var hitPoints = new PointCollection();
        void Add(Vector2 offset)
        {
            var point = new Point(origin.X + offset.X, origin.Y + offset.Y);
            borderPoints.Add(point);
            strokePoints.Add(point);
            hitPoints.Add(point);
        }

        string name;
        if (Layout.Mode == TransformHandleMode.Rotate)
        {
            for (var i = 0; i <= 80; i++)
            {
                Add(guide.At(i * Math.Tau / 80));
            }

            name = $"绕 {axis} 轴旋转";
        }
        else
        {
            var direction = guide.Direction;
            var tip = guide.Tip;
            var side = new Vector2(-direction.Y, direction.X);
            Add(Vector2.Zero);
            if (Layout.Mode == TransformHandleMode.Translate)
            {
                Add(tip);
                Add(tip - 10 * direction + 5 * side);
                Add(tip);
                Add(tip - 10 * direction - 5 * side);
                name = $"沿 {axis} 轴平移";
            }
            else
            {
                Add(tip - 5 * direction);
                Add(tip - 5 * direction + 5 * side);
                Add(tip + 5 * direction + 5 * side);
                Add(tip + 5 * direction - 5 * side);
                Add(tip - 5 * direction - 5 * side);
                Add(tip - 5 * direction);
                name = $"沿 {axis} 轴缩放";
            }
        }

        var visible = Layout.Mode == TransformHandleMode.Rotate || !guide.EndOn;
        outline.Visibility = stroke.Visibility = hit.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        outline.Points = borderPoints;
        stroke.Points = strokePoints;
        hit.Points = hitPoints;
        Canvas.SetLeft(label, origin.X + caption.X - label.Width / 2);
        Canvas.SetTop(label, origin.Y + caption.Y - label.Height / 2);
        AutomationProperties.SetName(label, name);
        ToolTipService.SetToolTip(label, name);
    }
}
