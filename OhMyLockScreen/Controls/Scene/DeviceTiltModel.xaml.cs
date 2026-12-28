using System.ComponentModel;
using System.Numerics;
using OhMyLockScreen.Services.Sensors;
using Windows.Foundation;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Media3D;

namespace OhMyLockScreen.Controls.Scene;

public sealed partial class DeviceTiltModel : UserControl
{
    private const float CameraDistance = 540;
    private static readonly Matrix4x4 View = Matrix4x4.CreateRotationY(-0.28f) * Matrix4x4.CreateRotationX(-0.32f);
    private SimulatedAccelerometerSource? _simulator;
    private uint? _pointerId;
    private Point _start;
    private double _horizontal;
    private double _vertical;

    public DeviceTiltModel()
    {
        InitializeComponent();
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        if (_simulator == null && DataContext is SimulatedAccelerometerSource simulator)
        {
            _simulator = simulator;
            simulator.PropertyChanged += OnPoseChanged;
            UpdateModel(simulator);
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        if (!IsLoaded && _simulator != null)
        {
            _simulator.PropertyChanged -= OnPoseChanged;
            _simulator = null;
            _pointerId = null;
        }
    }

    private void OnPoseChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (_simulator != null && args.PropertyName is nameof(SimulatedAccelerometerSource.HorizontalTilt)
            or nameof(SimulatedAccelerometerSource.VerticalTilt) or nameof(SimulatedAccelerometerSource.OrientationIndex))
        {
            UpdateModel(_simulator);
        }
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs args)
    {
        var point = args.GetCurrentPoint(this);
        if (_pointerId != null || _simulator == null || !point.Properties.IsLeftButtonPressed ||
            !((UIElement)sender).CapturePointer(args.Pointer))
        {
            return;
        }

        _pointerId = args.Pointer.PointerId;
        _start = point.Position;
        _horizontal = _simulator.HorizontalTilt;
        _vertical = _simulator.VerticalTilt;
        args.Handled = true;
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs args)
    {
        if (_pointerId != args.Pointer.PointerId || _simulator == null)
        {
            return;
        }

        var point = args.GetCurrentPoint(this).Position;
        var offset = new Vector2((float)(point.X - _start.X), (float)(point.Y - _start.Y));
        _simulator.DragFrom(_horizontal, _vertical, offset);
        args.Handled = true;
    }

    private void OnPointerEnded(object sender, PointerRoutedEventArgs args)
    {
        if (_pointerId == args.Pointer.PointerId)
        {
            _pointerId = null;
            ((UIElement)sender).ReleasePointerCapture(args.Pointer);
            args.Handled = true;
        }
    }

    private void UpdateModel(SimulatedAccelerometerSource simulator)
    {
        var pose = simulator.DeviceRotation * Matrix4x4.CreateRotationZ(simulator.ScreenRotation) * View;
        var halfWidth = (float)Front.Width / 2;
        var halfHeight = (float)Front.Height / 2;
        var halfDepth = (float)TopEdge.Height / 2;
        Project(Front, Matrix4x4.Identity, halfDepth, pose);
        Project(Back, Matrix4x4.CreateRotationY(MathF.PI), halfDepth, pose);
        Project(LeftEdge, Matrix4x4.CreateRotationY(-MathF.PI / 2), halfWidth, pose);
        Project(RightEdge, Matrix4x4.CreateRotationY(MathF.PI / 2), halfWidth, pose);
        Project(TopEdge, Matrix4x4.CreateRotationX(-MathF.PI / 2), halfHeight, pose);
        Project(BottomEdge, Matrix4x4.CreateRotationX(MathF.PI / 2), halfHeight, pose);
    }

    private static void Project(Border face, Matrix4x4 rotation, float distance, Matrix4x4 pose)
    {
        var world = Matrix4x4.CreateTranslation(0, 0, distance) * rotation * pose;
        // 相机位于 +Z 轴。只投影朝向相机的面，避免穿透机身看到背面。
        if (world.M33 * CameraDistance <= distance)
        {
            face.Visibility = Visibility.Collapsed;
            return;
        }

        var center = new Vector3((float)face.Width / 2, (float)face.Height / 2, 0);
        var flipY = Matrix4x4.CreateScale(1, -1, 1);
        var perspective = Matrix4x4.Identity;
        perspective.M34 = -1 / CameraDistance;
        var m = Matrix4x4.CreateTranslation(-center) * flipY * world * flipY * perspective *
            Matrix4x4.CreateTranslation(center);
        ((Matrix3DProjection)face.Projection).ProjectionMatrix = new Matrix3D(
            m.M11, m.M12, m.M13, m.M14,
            m.M21, m.M22, m.M23, m.M24,
            m.M31, m.M32, m.M33, m.M34,
            m.M41, m.M42, m.M43, m.M44);
        face.Visibility = Visibility.Visible;
    }
}
