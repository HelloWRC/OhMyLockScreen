using OhMyLockScreen.Shared.Models.Sensors;

namespace OhMyLockScreen.Shared.Abstractions.Services.Sensors;

/// <summary>隔离平台加速度计访问；释放句柄时必须停止采样并恢复默认上报间隔。</summary>
public interface IAccelerometerSource
{
    /// <summary>当前设备是否支持加速度计传感器；读取该属性不应启动连续采样。</summary>
    bool IsSupported { get; }

    IDisposable Watch(Action<AccelerometerSnapshot> publish);
}
