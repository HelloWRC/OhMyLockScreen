using System.Numerics;
using OhMyLockScreen.Models.Features.Layout;

namespace OhMyLockScreen.Services.Scene;

internal static class SceneProjection
{
    internal static Matrix4x4 Linear(Transform3DFeatureSettings settings)
    {
        var scale = Matrix4x4.CreateScale(
            Value(settings.ScaleX, 1, 100) * (settings.FlipHorizontal ? -1 : 1),
            Value(settings.ScaleY, 1, 100) * (settings.FlipVertical ? -1 : 1),
            Value(settings.ScaleZ, 1, 100));
        var skew = Matrix4x4.Identity;
        skew.M12 = MathF.Tan(Radians(settings.SkewY, 89));
        skew.M21 = MathF.Tan(Radians(settings.SkewX, 89));
        return scale * skew * Rotation(settings);
    }

    internal static Matrix4x4 Rotation(Transform3DFeatureSettings settings) =>
        Matrix4x4.CreateRotationX(Radians(settings.RotationX))
            * Matrix4x4.CreateRotationY(Radians(settings.RotationY))
            * Matrix4x4.CreateRotationZ(Radians(settings.Rotation));

    internal static Matrix4x4 Create(Transform3DFeatureSettings settings, double width, double height)
        => Create(settings, width, height, out _);

    internal static Matrix4x4 Create(Transform3DFeatureSettings settings, double width, double height,
        out Matrix4x4 localFrame)
    {
        var size = new Vector3((float)width, (float)height, 0);
        var pivot = new Vector3(
            Value(settings.OriginX, 0.5, 10) * size.X,
            Value(settings.OriginY, 0.5, 10) * size.Y,
            Value(settings.OriginZ));
        var offset = new Vector3(Value(settings.TranslateX), Value(settings.TranslateY), Value(settings.TranslateZ));
        var placement = Matrix4x4.CreateTranslation(pivot + offset);
        var world = Matrix4x4.CreateTranslation(-pivot) * Linear(settings) * placement;

        if (settings.IsPerspectiveEnabled)
        {
            // 四角都必须留在观察者前方，避免齐次除法越过零而翻转整个选框。
            var nearest = world.M43 + Math.Max(0, world.M13 * size.X) + Math.Max(0, world.M23 * size.Y);
            var distance = Math.Max(1, Value(settings.PerspectiveDistance, Transform3DFeatureSettings.DefaultPerspectiveDistance));
            distance = Math.Max(distance, nearest + Math.Max(1, Math.Abs(nearest) * 0.01f));
            var perspective = Matrix4x4.Identity;
            perspective.M34 = -1 / distance;
            var center = size / 2;
            var camera = Matrix4x4.CreateTranslation(-center) * perspective * Matrix4x4.CreateTranslation(center);
            world *= camera;
            placement *= camera;
        }

        // 手柄使用变换中心处的正交局部坐标系，保留深度和透视，避免缩放为零时丢失轴向。
        localFrame = Rotation(settings) * placement;

        // 只投影当前元素的平面，深度不参与父元素的投影或兄弟元素的绘制顺序。
        world.M13 = world.M23 = world.M43 = 0;
        world.M31 = world.M32 = world.M34 = 0;
        world.M33 = 1;
        return world;
    }

    private static float Radians(double angle, double limit = 36000)
        => Value(angle, 0, limit) % 360 * (MathF.PI / 180);

    private static float Value(double value, double fallback = 0, double limit = 100000)
        => (float)(double.IsFinite(value) ? Math.Clamp(value, -limit, limit) : fallback);
}
