using System.ComponentModel;
using System.Numerics;
using System.Reactive.Disposables;
using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Shared.Abstractions.Services.Sensors;
using OhMyLockScreen.Shared.Models.Sensors;
using Windows.UI.Xaml;

namespace OhMyLockScreen.Services.Sensors;

/// <summary>仅供单个场景预览视图使用，读数和交互均在该视图的 UI 线程上执行。</summary>
internal sealed partial class SimulatedAccelerometerSource(TimeProvider clock) : ObservableObject, IAccelerometerSource
{
    [ObservableProperty]
    private bool _isEnabled;

    [ObservableProperty]
    private double _horizontalTilt;

    [ObservableProperty]
    private double _verticalTilt;

    [ObservableProperty]
    private int _orientationIndex;

    [ObservableProperty]
    private bool _isFailed;

    [ObservableProperty]
    private bool _isSampling;

    public bool IsSupported => true;

    // 设备坐标为右、上、朝向观察者。模型与传感器共用相同的旋转顺序。
    internal Matrix4x4 DeviceRotation =>
        Matrix4x4.CreateRotationY(float.DegreesToRadians((float)HorizontalTilt)) *
        Matrix4x4.CreateRotationX(float.DegreesToRadians((float)VerticalTilt));

    internal float ScreenRotation => -OrientationIndex * MathF.PI / 2;

    internal void DragFrom(double horizontal, double vertical, Vector2 displacement)
    {
        var delta = Vector2.Transform(displacement, Matrix3x2.CreateRotation(ScreenRotation));
        HorizontalTilt = Math.IEEERemainder(Math.Round(horizontal + delta.X), 360);
        VerticalTilt = Math.IEEERemainder(Math.Round(vertical + delta.Y), 360);
    }

    internal void ResetPose()
    {
        HorizontalTilt = 0;
        VerticalTilt = 0;
        OrientationIndex = 0;
    }

    public IDisposable Watch(Action<AccelerometerSnapshot> publish)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        timer.Tick += OnTick;
        PropertyChanged += OnInputChanged;
        IsSampling = true;
        UpdateSampling();

        return Disposable.Create(() =>
        {
            PropertyChanged -= OnInputChanged;
            timer.Stop();
            timer.Tick -= OnTick;
            IsSampling = false;
        });

        void OnTick(object sender, object args) => publish(CreateReading());

        void OnInputChanged(object? sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName == nameof(IsFailed))
            {
                UpdateSampling();
            }
            else if (args.PropertyName == nameof(OrientationIndex) && !IsFailed)
            {
                publish(CreateReading());
            }
        }

        void UpdateSampling()
        {
            if (IsFailed)
            {
                timer.Stop();
                publish(AccelerometerSnapshot.Unavailable);
                return;
            }

            timer.Start();
            publish(CreateReading());
        }
    }

    private AccelerometerSnapshot CreateReading()
    {
        // 将世界重力变换到设备局部坐标，再应用 Windows 的屏幕方向变换。
        var gravity = Vector3.TransformNormal(-Vector3.UnitZ, Matrix4x4.Transpose(DeviceRotation));
        var orientation = OrientationIndex switch
        {
            1 => AccelerometerOrientation.Portrait,
            2 => AccelerometerOrientation.LandscapeFlipped,
            3 => AccelerometerOrientation.PortraitFlipped,
            _ => AccelerometerOrientation.Landscape
        };
        return new AccelerometerSnapshot
        {
            IsAvailable = true,
            Acceleration = Vector3.TransformNormal(gravity, Matrix4x4.CreateRotationZ(ScreenRotation)),
            Orientation = orientation,
            Timestamp = clock.GetUtcNow()
        };
    }
}
