using System.Numerics;
using OhMyLockScreen.Shared.Helpers.UI;
using Windows.Foundation;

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

    internal static ScenePlane Flatten(Matrix4x4 matrix)
    {
        matrix.M13 = matrix.M23 = matrix.M43 = 0;
        matrix.M31 = matrix.M32 = matrix.M34 = 0;
        matrix.M33 = 1;
        return new ScenePlane(matrix);
    }

    internal static bool TryProject(Matrix4x4 matrix, double width, double height, out ScenePlane plane)
    {
        // 跨越相机平面的四边形无法作为可拖动的选框。
        var nearest = matrix.M44 + Math.Min(0, matrix.M14 * width) + Math.Min(0, matrix.M24 * height);
        plane = default;
        if (!double.IsFinite(nearest) || nearest <= 1e-6)
        {
            return false;
        }

        // 此时已有完整矩阵，直接保留 XY 和齐次分母，避免从四角二次拟合。
        var projected = Flatten(matrix);
        var b = projected.Map(new Point(width, 0));
        var c = projected.Map(new Point(width, height));
        var d = projected.Map(new Point(0, height));
        var bx = b.X - c.X;
        var by = b.Y - c.Y;
        var dx = d.X - c.X;
        var dy = d.Y - c.Y;
        var determinant = bx * dy - by * dx;
        var longest = Math.Max(double.Hypot(bx, by), double.Hypot(dx, dy));
        if (!(width > 0 && height > 0) || !double.IsFinite(determinant)
            || Math.Abs(determinant) <= Math.Max(1e-6, longest * 0.001))
        {
            return false;
        }

        plane = projected;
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
