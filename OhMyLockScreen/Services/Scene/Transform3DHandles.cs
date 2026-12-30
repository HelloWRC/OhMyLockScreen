using System.Numerics;
using OhMyLockScreen.Models.Features.Layout;
using Windows.Foundation;

namespace OhMyLockScreen.Services.Scene;

internal enum TransformHandleMode
{
    None,
    Translate,
    Rotate,
    Scale
}

internal enum TransformAxis
{
    X,
    Y,
    Z
}

// U、V 的前两项是相对投影中心的屏幕增量，第三项是齐次分母的增量。
internal readonly record struct AxisGuide(Vector3 U, Vector3 V, float Radius)
{
    private Vector2 Primary => new(U.X, U.Y);
    private Vector2 Secondary => new(V.X, V.Y);
    internal bool EndOn => Primary.Length() * Radius < 2;
    internal Vector2 Direction => EndOn ? -Vector2.UnitY : Vector2.Normalize(Primary);
    internal Vector2 Tip => Project(U * Radius);

    internal Vector2 At(double radians) =>
        Project((U * (float)Math.Cos(radians) + V * (float)Math.Sin(radians)) * Radius);

    private static Vector2 Project(Vector3 offset) => new Vector2(offset.X, offset.Y) / (1 + offset.Z);

    internal double Distance(float pixels)
    {
        if (EndOn)
        {
            return pixels;
        }

        // 解 pixels = t * |U.xy| / (1 + t * U.z)，避免沿视线倾斜的轴拖动时逐渐脱手。
        var denominator = Primary.Length() - pixels * U.Z;
        return denominator > 1e-5f ? pixels / denominator : double.NaN;
    }

    internal bool TryAngle(Vector2 position, out double angle)
    {
        var x = Primary - position * U.Z;
        var y = Secondary - position * V.Z;
        var determinant = Cross(x, y);
        if (Math.Abs(determinant) * Radius < Math.Max(x.Length(), y.Length()) * 2 || determinant == 0)
        {
            angle = 0;
            return false;
        }

        angle = Math.Atan2(Cross(x, position) / determinant, Cross(position, y) / determinant);
        return true;
    }

    internal Vector2 EdgeTangent => Vector2.Normalize(
        Primary.LengthSquared() > Secondary.LengthSquared() ? Primary : Secondary);

    private static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;
}

internal readonly record struct TransformHandleLayout(
    TransformHandleMode Mode, Point Origin, AxisGuide X, AxisGuide Y, AxisGuide Z)
{
    internal const float Radius = 64;

    internal AxisGuide this[TransformAxis axis] => axis switch
    {
        TransformAxis.X => X,
        TransformAxis.Y => Y,
        _ => Z
    };

    internal static TransformHandleLayout Create(TransformHandleMode mode, Transform3DFeatureSettings settings,
        double width, double height, Matrix4x4 outer) =>
        Project(mode, SceneProjection.FromSettings(settings, width, height).Frame * outer);

    internal static TransformHandleLayout Project(TransformHandleMode mode, Matrix4x4 frame)
    {
        if (frame.M44 < 1e-6f || !float.IsFinite(frame.M44))
        {
            return default;
        }

        var center = new Vector2(frame.M41, frame.M42) / frame.M44;
        Vector3 Axis(float x, float y, float w) =>
            new Vector3(x - center.X * w, y - center.Y * w, w) / frame.M44;

        var x = Axis(frame.M11, frame.M12, frame.M14);
        var y = Axis(frame.M21, frame.M22, frame.M24);
        var z = Axis(frame.M31, frame.M32, frame.M34);

        // 三轴共用一个半径，只抵消整体缩放，保留透视远近和轴向缩短。
        var rowX = new Vector3(x.X, y.X, z.X);
        var rowY = new Vector3(x.Y, y.Y, z.Y);
        var rowW = new Vector3(x.Z, y.Z, z.Z);
        var scale = Math.Max(rowX.Length(), rowY.Length());
        if (!float.IsFinite(scale) || !float.IsFinite(rowW.Length()) || scale < 1e-6f)
        {
            return default;
        }

        var radius = Radius / (scale + Radius * rowW.Length());
        var origin = new Point(center.X, center.Y);
        return mode == TransformHandleMode.Rotate
            ? new(mode, origin, new(y, z, radius), new(z, x, radius), new(x, y, radius))
            : new(mode, origin, new(x, default, radius), new(y, default, radius), new(z, default, radius));
    }
}

internal sealed class TransformAxisDrag
{
    private readonly Transform3DFeatureSettings.BaseValueView _settings;
    private readonly TransformAxis _axis;
    private readonly AxisGuide _guide;
    private readonly Vector2 _start;
    private readonly Vector2 _center;
    private readonly Matrix4x4 _rotation;
    private readonly Vector3 _translation;
    private readonly Vector3 _localAxis;
    private readonly double _initialScale;
    private readonly double _otherScale;
    private readonly bool _edgeOn;
    private double _previousAngle;
    private double _angle;

    internal TransformHandleMode Mode { get; }

    internal TransformAxisDrag(Transform3DFeatureSettings settings, TransformHandleLayout layout,
        TransformAxis axis, Point pointer)
    {
        _settings = settings.BaseValues;
        _axis = axis;
        _guide = layout[axis];
        Mode = layout.Mode;
        _center = new Vector2((float)layout.Origin.X, (float)layout.Origin.Y);
        _start = new Vector2((float)pointer.X, (float)pointer.Y);
        // 平移沿按下时可见的局部轴进行，旋转增量则叠加到基础姿态。
        _rotation = Mode == TransformHandleMode.Translate
            ? SceneProjection.FromSettings(settings, 0, 0).Rotation
            : SceneProjection.BaseLinearPose(_settings).Rotation;
        _translation = new Vector3((float)_settings.TranslateX, (float)_settings.TranslateY, (float)_settings.TranslateZ);
        _localAxis = axis switch
        {
            TransformAxis.X => Vector3.UnitX,
            TransformAxis.Y => Vector3.UnitY,
            _ => Vector3.UnitZ
        };
        _initialScale = axis switch
        {
            TransformAxis.X => _settings.ScaleX,
            TransformAxis.Y => _settings.ScaleY,
            _ => _settings.ScaleZ
        };
        _otherScale = axis == TransformAxis.X ? _settings.ScaleY : _settings.ScaleX;
        _edgeOn = Mode == TransformHandleMode.Rotate && !_guide.TryAngle(_start - _center, out _previousAngle);
    }

    internal void Update(Point point, bool shift)
    {
        var current = new Vector2((float)point.X, (float)point.Y);
        if (!float.IsFinite(current.X) || !float.IsFinite(current.Y))
        {
            return;
        }

        var pixels = Vector2.Dot(current - _start, _guide.Direction);
        switch (Mode)
        {
            case TransformHandleMode.Translate:
                Translate(_guide.Distance(pixels));
                break;
            case TransformHandleMode.Rotate:
                Rotate(current, shift);
                break;
            case TransformHandleMode.Scale:
                Scale(pixels, shift);
                break;
        }
    }

    private void Translate(double distance)
    {
        if (!double.IsFinite(distance))
        {
            return;
        }

        var movement = Vector3.TransformNormal(_localAxis, _rotation) * (float)distance;
        var value = _translation + movement;
        _settings.TranslateX = Math.Round(Math.Clamp(value.X, -100000, 100000), 2);
        _settings.TranslateY = Math.Round(Math.Clamp(value.Y, -100000, 100000), 2);
        _settings.TranslateZ = Math.Round(Math.Clamp(value.Z, -100000, 100000), 2);
    }

    private void Rotate(Vector2 current, bool snap)
    {
        if (_edgeOn)
        {
            // 环侧对观察者时没有可逆的二维角度，沿投影线拖动仍能旋转。
            _angle = Vector2.Dot(current - _start, _guide.EdgeTangent) / TransformHandleLayout.Radius;
        }
        else
        {
            if (Vector2.DistanceSquared(current, _center) < 4 || !_guide.TryAngle(current - _center, out var angle))
            {
                return;
            }

            _angle += Math.IEEERemainder(angle - _previousAngle, Math.Tau);
            _previousAngle = angle;
        }

        var radians = snap ? Math.Round(_angle / (Math.PI / 12), MidpointRounding.AwayFromZero) * (Math.PI / 12) : _angle;
        var delta = Matrix4x4.CreateFromAxisAngle(_localAxis, (float)radians);
        SetRotation(delta * _rotation);
    }

    private void SetRotation(Matrix4x4 matrix)
    {
        // 序列化仍使用 X→Y→Z 欧拉角，取最接近上一次显示值的等价分解，跨过 ±90° 时不跳转。
        var cosY = double.Hypot(matrix.M11, matrix.M12);
        var y = Math.Atan2(-matrix.M13, cosY);
        double x;
        double z;
        if (cosY < 1e-5)
        {
            x = _settings.RotationX * Math.PI / 180;
            z = Math.CopySign(1, y) * x - Math.Atan2(matrix.M21, matrix.M22);
        }
        else
        {
            x = Math.Atan2(matrix.M23, matrix.M33);
            z = Math.Atan2(matrix.M12, matrix.M11);
            if (Math.Abs(Math.IEEERemainder(x - _settings.RotationX * Math.PI / 180, Math.Tau)) > Math.PI / 2
                && Math.Abs(Math.IEEERemainder(z - _settings.Rotation * Math.PI / 180, Math.Tau)) > Math.PI / 2)
            {
                x += Math.PI;
                y = Math.PI - y;
                z += Math.PI;
            }
        }

        static double Near(double radians, double current) =>
            Math.Round(Math.Clamp(current + Math.IEEERemainder(radians * 180 / Math.PI - current, 360), -36000, 36000), 3);

        _settings.RotationX = Near(x, _settings.RotationX);
        _settings.RotationY = Near(y, _settings.RotationY);
        _settings.Rotation = Near(z, _settings.Rotation);
    }

    private void Scale(float pixels, bool shift)
    {
        var delta = _guide.EndOn ? pixels / TransformHandleLayout.Radius : _guide.Distance(pixels) / _guide.Radius;
        if (!double.IsFinite(delta))
        {
            return;
        }

        var scale = Math.Round(Math.Clamp(_initialScale + delta, -100, 100), 3);
        if (_axis == TransformAxis.Z)
        {
            _settings.ScaleZ = scale;
            return;
        }

        var locked = _settings.IsScaleLocked ^ shift;
        var linked = Math.Abs(_initialScale) < 1e-6
            ? scale
            : Math.Round(Math.Clamp(_otherScale * scale / _initialScale, -100, 100), 3);
        _settings.ScaleX = _axis == TransformAxis.X ? scale : locked ? linked : _otherScale;
        _settings.ScaleY = _axis == TransformAxis.Y ? scale : locked ? linked : _otherScale;
    }
}
