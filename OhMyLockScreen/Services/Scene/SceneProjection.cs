using System.Numerics;
using OhMyLockScreen.Models.Features.Layout;
using Windows.Foundation;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Media3D;

namespace OhMyLockScreen.Services.Scene;

internal static class SceneProjection
{
    internal readonly record struct Pose(Vector3 Center, Vector3 Scale, Vector3 Angles, Vector3 Translation)
    {
        internal Matrix4x4 Rotation =>
            Matrix4x4.CreateRotationX(float.DegreesToRadians(Angles.X))
            * Matrix4x4.CreateRotationY(float.DegreesToRadians(Angles.Y))
            * Matrix4x4.CreateRotationZ(float.DegreesToRadians(Angles.Z));

        internal Matrix4x4 Linear => Matrix4x4.CreateScale(Scale) * Rotation;

        // 手柄保留局部轴向，缩放为零时也能拖回。
        internal Matrix4x4 Frame => Rotation * Matrix4x4.CreateTranslation(Center + Translation);

        internal Matrix4x4 Matrix => Matrix4x4.CreateTranslation(-Center) * Matrix4x4.CreateScale(Scale) * Frame;

        internal void Apply(CompositeTransform3D transform)
        {
            transform.CenterX = Center.X;
            transform.CenterY = Center.Y;
            transform.CenterZ = Center.Z;
            transform.ScaleX = Scale.X;
            transform.ScaleY = Scale.Y;
            transform.ScaleZ = Scale.Z;
            // UWP 的正旋转方向与编辑器和 System.Numerics 的约定相反。
            transform.RotationX = -Angles.X;
            transform.RotationY = -Angles.Y;
            transform.RotationZ = -Angles.Z;
            transform.TranslateX = Translation.X;
            transform.TranslateY = Translation.Y;
            transform.TranslateZ = Translation.Z;
        }
    }

    internal static Pose FromSettings(Transform3DFeatureSettings settings, double width, double height) => new(
        new Vector3(Value(settings.OriginX, 0.5, 10) * (float)width,
            Value(settings.OriginY, 0.5, 10) * (float)height, Value(settings.OriginZ)),
        Scale(settings.ScaleX, settings.ScaleY, settings.ScaleZ, settings.FlipHorizontal, settings.FlipVertical),
        Angles(settings.RotationX, settings.RotationY, settings.Rotation),
        new Vector3(Value(settings.TranslateX), Value(settings.TranslateY), Value(settings.TranslateZ)));

    internal static Pose BaseLinearPose(Transform3DFeatureSettings.BaseValueView values) => new(
        default, Scale(values.ScaleX, values.ScaleY, values.ScaleZ, values.FlipHorizontal, values.FlipVertical),
        Angles(values.RotationX, values.RotationY, values.Rotation), default);

    private static Vector3 Scale(double x, double y, double z, bool flipX, bool flipY) => new(
        Value(x, 1, 100) * (flipX ? -1 : 1), Value(y, 1, 100) * (flipY ? -1 : 1), Value(z, 1, 100));

    private static Vector3 Angles(double x, double y, double z) => new(
        Value(x, 0, 36000), Value(y, 0, 36000), Value(z, 0, 36000));

    internal static Matrix4x4 Create(Transform3DFeatureSettings settings, double width, double height)
        => FromSettings(settings, width, height).Matrix;

    internal static Matrix4x4 Camera(double depth, double centerX, double centerY)
    {
        var matrix = Matrix4x4.Identity;
        matrix.M34 = (float)(-1 / depth);
        matrix.M31 = (float)(-centerX / depth);
        matrix.M32 = (float)(-centerY / depth);
        return matrix;
    }

    private static Matrix4x4 Local(FrameworkElement element) => element.Transform3D switch
    {
        PerspectiveTransform3D camera => Camera(camera.Depth,
            element.ActualWidth / 2 + camera.OffsetX, element.ActualHeight / 2 + camera.OffsetY),
        CompositeTransform3D t => new Pose(
            new Vector3((float)t.CenterX, (float)t.CenterY, (float)t.CenterZ),
            new Vector3((float)t.ScaleX, (float)t.ScaleY, (float)t.ScaleZ),
            new Vector3(-(float)t.RotationX, -(float)t.RotationY, -(float)t.RotationZ),
            new Vector3((float)t.TranslateX, (float)t.TranslateY, (float)t.TranslateZ)).Matrix,
        _ => Matrix4x4.Identity
    };

    internal static bool TryCapture(FrameworkElement target, UIElement viewport, out ScenePlane plane,
        out Matrix4x4 outer, float depth = 0)
    {
        plane = default;
        outer = Matrix4x4.Identity;
        try
        {
            // UWP 的 TransformToVisual 包含布局、二维变换和视差，但不包含 Transform3D。
            // 在每个三维节点处分段，直到抵达视口后才将深度投影到平面。
            var start = target;
            for (DependencyObject? node = VisualTreeHelper.GetParent(target); node != null;
                 node = VisualTreeHelper.GetParent(node))
            {
                if (node == viewport)
                {
                    outer *= Layout(start, viewport);
                    var matrix = Local(target) * outer;
                    if (depth != 0)
                    {
                        matrix = Matrix4x4.CreateTranslation(0, 0, depth) * matrix;
                    }

                    return ScenePlane.TryProject(matrix, target.ActualWidth, target.ActualHeight, out plane);
                }

                if (node is FrameworkElement { Transform3D: not null } ancestor)
                {
                    outer *= Layout(start, ancestor) * Local(ancestor);
                    start = ancestor;
                }
            }
        }
        catch (Exception)
        {
            // 视图卸载时可能已经断开视觉树。
        }

        outer = default;
        return false;
    }

    internal static bool TryGetDragDepth(FrameworkElement target, UIElement viewport, Point pointer, out float depth)
    {
        depth = 0;
        if (target.Transform3D is not CompositeTransform3D)
        {
            return true;
        }

        if (!TryCapture(target, viewport, out var plane, out _) || !plane.TryInverse(out var inverse))
        {
            return false;
        }

        // 布局平移发生在父坐标系中，沿按下点的深度反算才能让倾斜的物体跟住指针。
        var local = inverse.Map(pointer);
        var matrix = Local(target);
        depth = (float)local.X * matrix.M13 + (float)local.Y * matrix.M23 + matrix.M43;
        return float.IsFinite(depth);
    }

    private static Matrix4x4 Layout(FrameworkElement from, UIElement to)
    {
        var transform = from.TransformToVisual(to);
        var origin = transform.TransformPoint(new Point());
        var x = transform.TransformPoint(new Point(100, 0));
        var y = transform.TransformPoint(new Point(0, 100));
        return new Matrix4x4(
            (float)((x.X - origin.X) / 100), (float)((x.Y - origin.Y) / 100), 0, 0,
            (float)((y.X - origin.X) / 100), (float)((y.Y - origin.Y) / 100), 0, 0,
            0, 0, 1, 0,
            (float)origin.X, (float)origin.Y, 0, 1);
    }

    private static float Value(double value, double fallback = 0, double limit = 100000)
        => (float)(double.IsFinite(value) ? Math.Clamp(value, -limit, limit) : fallback);
}
