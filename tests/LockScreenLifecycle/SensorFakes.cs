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

internal sealed class FakeAccelerometerSource : IAccelerometerSource
{
    private readonly List<Action<AccelerometerSnapshot>> _subscribers = [];

    public bool IsSupported { get; set; } = true;

    public bool FailWatchWithUnavailable { get; set; }

    public AccelerometerSnapshot? InitialSnapshot { get; set; }

    public int WatchCount { get; private set; }

    public int ActiveWatchCount => _subscribers.Count;

    public IDisposable Watch(Action<AccelerometerSnapshot> publish)
    {
        WatchCount++;
        if (FailWatchWithUnavailable)
        {
            publish(AccelerometerSnapshot.Unavailable);
            return Disposable.Empty;
        }

        _subscribers.Add(publish);
        if (InitialSnapshot != null)
        {
            publish(InitialSnapshot);
        }

        return Disposable.Create(() => _subscribers.Remove(publish));
    }

    public void Publish(AccelerometerSnapshot snapshot)
    {
        foreach (var publish in _subscribers.ToArray())
        {
            publish(snapshot);
        }
    }
}
