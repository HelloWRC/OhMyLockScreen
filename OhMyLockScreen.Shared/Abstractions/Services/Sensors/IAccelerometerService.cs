using OhMyLockScreen.Shared.Models.Sensors;

namespace OhMyLockScreen.Shared.Abstractions.Services.Sensors;

public interface IAccelerometerService
{
    /// <summary>当前设备是否支持姿态（加速度计）传感器；读取该属性不会启动采样。</summary>
    bool IsSupported { get; }

    AccelerometerSnapshot State { get; }

    event EventHandler<AccelerometerSnapshot>? Changed;

    IDisposable Acquire();
}
