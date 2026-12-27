using System.Reactive.Disposables;
using Microsoft.Extensions.Logging;
using OhMyLockScreen.Shared.Abstractions.Services.Sensors;
using OhMyLockScreen.Shared.Models.Sensors;

namespace OhMyLockScreen.Services.Sensors;

public sealed class WindowsAccelerometerSource(ILogger<WindowsAccelerometerSource> logger) : IAccelerometerSource
{
    public bool IsSupported => false;

    public IDisposable Watch(Action<AccelerometerSnapshot> publish)
    {
        _ = logger;
        publish(AccelerometerSnapshot.Unavailable);
        return Disposable.Empty;
    }
}
