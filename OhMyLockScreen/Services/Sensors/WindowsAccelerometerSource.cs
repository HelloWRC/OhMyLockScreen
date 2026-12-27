using System.Numerics;
using System.Reactive.Disposables;
using Microsoft.Extensions.Logging;
using OhMyLockScreen.Shared.Abstractions.Services.Sensors;
using OhMyLockScreen.Shared.Models.Sensors;
using Windows.Devices.Sensors;
using Windows.Foundation;
using Windows.Graphics.Display;

namespace OhMyLockScreen.Services.Sensors;

public sealed class WindowsAccelerometerSource(ILogger<WindowsAccelerometerSource> logger) : IAccelerometerSource
{
    private const uint DesiredReportIntervalMs = 16;
    private readonly Lazy<bool> _isSupported = new(() =>
    {
        try
        {
            return Accelerometer.GetDefault() != null;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "检测默认加速度计设备失败");
            return false;
        }
    });

    public bool IsSupported => _isSupported.Value;

    public IDisposable Watch(Action<AccelerometerSnapshot> publish)
    {
        ArgumentNullException.ThrowIfNull(publish);

        Accelerometer? accelerometer;
        try
        {
            accelerometer = Accelerometer.GetDefault();
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "无法获取默认加速度计设备");
            publish(AccelerometerSnapshot.Unavailable);
            return Disposable.Empty;
        }

        if (accelerometer == null)
        {
            logger.LogDebug("当前设备未检测到可用加速度计");
            publish(AccelerometerSnapshot.Unavailable);
            return Disposable.Empty;
        }

        var sync = new Lock();
        var stopped = false;
        DisplayInformation? displayInformation = null;

        try
        {
            var minimumInterval = accelerometer.MinimumReportInterval;
            accelerometer.ReportInterval = minimumInterval > DesiredReportIntervalMs
                ? minimumInterval
                : DesiredReportIntervalMs;
            displayInformation = TryAttachDisplayOrientation(accelerometer, OnOrientationChanged);
            accelerometer.ReadingChanged += OnReadingChanged;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "无法订阅加速度计读数");
            DetachDisplayOrientation(displayInformation, OnOrientationChanged);
            RestoreDefaultReportInterval(accelerometer);
            publish(AccelerometerSnapshot.Unavailable);
            return Disposable.Empty;
        }

        try
        {
            PublishReading(accelerometer.GetCurrentReading());
        }
        catch (Exception exception)
        {
            logger.LogDebug(exception, "读取初始加速度计状态失败，将等待后续读数事件");
        }

        return Disposable.Create(() =>
        {
            lock (sync)
            {
                stopped = true;
            }

            DetachDisplayOrientation(displayInformation, OnOrientationChanged);

            try
            {
                accelerometer.ReadingChanged -= OnReadingChanged;
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "退订加速度计读数事件失败");
            }

            // 归还默认采样间隔，避免在无订阅者或挂起后继续保持高频唤醒。
            RestoreDefaultReportInterval(accelerometer);
        });

        void OnOrientationChanged(DisplayInformation sender, object args)
        {
            try
            {
                accelerometer.ReadingTransform = sender.CurrentOrientation;
            }
            catch (Exception exception)
            {
                logger.LogDebug(exception, "同步加速度计屏幕方向变换失败");
            }
        }

        void OnReadingChanged(Accelerometer sender, AccelerometerReadingChangedEventArgs args)
        {
            try
            {
                PublishReading(args.Reading);
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "处理加速度计读数失败");
            }
        }

        void PublishReading(AccelerometerReading? reading)
        {
            if (reading == null || !TryCreateSnapshot(reading, out var snapshot))
            {
                return;
            }

            lock (sync)
            {
                if (stopped)
                {
                    return;
                }
            }

            publish(snapshot);
        }
    }

    private DisplayInformation? TryAttachDisplayOrientation(
        Accelerometer accelerometer,
        TypedEventHandler<DisplayInformation, object> handler)
    {
        try
        {
            var displayInformation = DisplayInformation.GetForCurrentView();
            accelerometer.ReadingTransform = displayInformation.CurrentOrientation;
            displayInformation.OrientationChanged += handler;
            return displayInformation;
        }
        catch (Exception exception)
        {
            // Desktop XAML Island 或无 CoreWindow 的调用线程无法访问 DisplayInformation，保持默认方向即可。
            logger.LogDebug(exception, "当前视图无法订阅 DisplayInformation，沿用加速度计默认方向");
            return null;
        }
    }

    private static void DetachDisplayOrientation(
        DisplayInformation? displayInformation,
        TypedEventHandler<DisplayInformation, object> handler)
    {
        if (displayInformation == null)
        {
            return;
        }

        try
        {
            displayInformation.OrientationChanged -= handler;
        }
        catch
        {
            // 视图关闭阶段忽略解绑异常。
        }
    }

    private void RestoreDefaultReportInterval(Accelerometer accelerometer)
    {
        try
        {
            accelerometer.ReadingTransform = DisplayOrientations.None;
            accelerometer.ReportInterval = 0;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "恢复加速度计默认采样间隔失败");
        }
    }

    private static bool TryCreateSnapshot(AccelerometerReading reading, out AccelerometerSnapshot snapshot)
    {
        var x = reading.AccelerationX;
        var y = reading.AccelerationY;
        var z = reading.AccelerationZ;
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(z))
        {
            snapshot = AccelerometerSnapshot.Unavailable;
            return false;
        }

        snapshot = new AccelerometerSnapshot
        {
            IsAvailable = true,
            Acceleration = new Vector3((float)x, (float)y, (float)z),
            Timestamp = reading.Timestamp
        };
        return true;
    }
}
