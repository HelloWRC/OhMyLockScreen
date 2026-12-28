using System.Numerics;
using OhMyLockScreen.Shared.Helpers.UI;
using Windows.Foundation;
using Windows.UI.Xaml.Media;

namespace OhMyLockScreen.Services.Scene;

/// <summary>保存拖动开始时的平面投影，含父容器的透视、视差和画布缩放。</summary>
internal readonly record struct ScenePlane(Matrix4x4 Matrix)
{
    internal static ScenePlane Identity => new(Matrix4x4.Identity);

    internal static ScenePlane From(BrushEditorMatrix m) => new(new Matrix4x4(
        (float)m.M11, (float)m.M12, 0, 0,
        (float)m.M21, (float)m.M22, 0, 0,
        0, 0, 1, 0,
        (float)m.X, (float)m.Y, 0, 1));

    internal ScenePlane Then(ScenePlane next) => new(Matrix * next.Matrix);

    internal bool TryInverse(out ScenePlane inverse)
    {
        var success = Matrix4x4.Invert(Matrix, out var matrix);
        inverse = new ScenePlane(matrix);
        return success && float.IsFinite(matrix.M44);
    }

    internal Point Map(Point point)
    {
        var v = Vector4.Transform(new Vector4((float)point.X, (float)point.Y, 0, 1), Matrix);
        return Math.Abs(v.W) > 1e-7f
            ? new Point(v.X / v.W, v.Y / v.W)
            : new Point(double.NaN, double.NaN);
    }

    internal static bool TryCapture(GeneralTransform? transform, double width, double height, out ScenePlane plane)
    {
        plane = default;
        if (transform == null || width <= 0 || height <= 0)
        {
            return false;
        }

        try
        {
            return TryFromCorners(width, height,
                transform.TransformPoint(new Point()),
                transform.TransformPoint(new Point(width, 0)),
                transform.TransformPoint(new Point(width, height)),
                transform.TransformPoint(new Point(0, height)), out plane);
        }
        catch (Exception)
        {
            // XAML 在视图卸载或投影退化时可能无法转换坐标。
            return false;
        }
    }

    internal static bool TryFromCorners(double width, double height, Point a, Point b, Point c, Point d, out ScenePlane plane)
    {
        // 解单位正方形到四边形的单应矩阵。g、h 是齐次分母在两个方向上的增量。
        plane = default;
        var bx = b.X - c.X;
        var by = b.Y - c.Y;
        var dx = d.X - c.X;
        var dy = d.Y - c.Y;
        var ex = a.X - b.X + c.X - d.X;
        var ey = a.Y - b.Y + c.Y - d.Y;
        var determinant = bx * dy - by * dx;
        var longest = Math.Max(double.Hypot(bx, by), double.Hypot(dx, dy));
        if (!(width > 0 && height > 0) || !double.IsFinite(determinant)
            || Math.Abs(determinant) <= Math.Max(1e-6, longest * 0.001))
        {
            return false;
        }

        var g = (ex * dy - ey * dx) / determinant;
        var h = (bx * ey - by * ex) / determinant;
        if (!double.IsFinite(g + h) || Math.Min(Math.Min(g, h), g + h) <= -1)
        {
            return false;
        }

        plane = new ScenePlane(new Matrix4x4(
            (float)((b.X - a.X + g * b.X) / width), (float)((b.Y - a.Y + g * b.Y) / width), 0, (float)(g / width),
            (float)((d.X - a.X + h * d.X) / height), (float)((d.Y - a.Y + h * d.Y) / height), 0, (float)(h / height),
            0, 0, 1, 0,
            (float)a.X, (float)a.Y, 0, 1));
        return true;
    }

    internal bool Contains(Point point, double width, double height)
    {
        if (!TryInverse(out var inverse))
        {
            return false;
        }

        var local = inverse.Map(point);
        return local.X >= 0 && local.X <= width && local.Y >= 0 && local.Y <= height;
    }
}
