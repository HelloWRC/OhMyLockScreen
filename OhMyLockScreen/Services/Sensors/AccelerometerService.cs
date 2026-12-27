using System.Reactive.Disposables;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OhMyLockScreen.Shared.Abstractions.Services.Sensors;
using OhMyLockScreen.Shared.Models.Sensors;

namespace OhMyLockScreen.Services.Sensors;

/// <summary>按引用计数租约在多视图间共享单个加速度计监听。</summary>
public sealed class AccelerometerService(IAccelerometerSource source, ILogger<AccelerometerService> logger)
    : IAccelerometerService, IHostedService, IDisposable
{
    private readonly Lock _sync = new();
    private Entry? _entry;
    private AccelerometerSnapshot _state = AccelerometerSnapshot.Unavailable;
    private bool _disposed;

    public bool IsSupported => !_disposed && source.IsSupported;

    public AccelerometerSnapshot State => Volatile.Read(ref _state);

    public event EventHandler<AccelerometerSnapshot>? Changed;

    public IDisposable Acquire()
    {
        Entry entry;
        bool start;
        lock (_sync)
        {
            if (_disposed)
            {
                return Disposable.Empty;
            }

            start = _entry == null;
            entry = _entry ??= new Entry();
            ++entry.Users;
        }

        if (start)
        {
            IDisposable? observer = null;
            try
            {
                observer = source.Watch(snapshot => Publish(entry, snapshot));
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "无法启动加速度计监听");
                Publish(entry, AccelerometerSnapshot.Unavailable);
            }

            lock (_sync)
            {
                if (ReferenceEquals(_entry, entry) && !_disposed)
                {
                    entry.Observer = observer;
                    observer = null;
                }
            }

            DisposeObserver(observer);
        }

        return Disposable.Create(() => Release(entry));
    }

    private void Publish(Entry entry, AccelerometerSnapshot? snapshot)
    {
        var next = snapshot ?? AccelerometerSnapshot.Unavailable;
        lock (_sync)
        {
            if (_disposed || !ReferenceEquals(_entry, entry) || entry.State == next)
            {
                return;
            }

            entry.State = next;
            Volatile.Write(ref _state, next);
        }

        Changed?.Invoke(this, next);
    }

    private void Release(Entry entry)
    {
        IDisposable? observer;
        lock (_sync)
        {
            if (!ReferenceEquals(_entry, entry) || --entry.Users > 0)
            {
                return;
            }

            _entry = null;
            observer = entry.Observer;
            Volatile.Write(ref _state, AccelerometerSnapshot.Unavailable);
        }

        DisposeObserver(observer);
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken)
    {
        Dispose();
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        IDisposable? observer;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            observer = _entry?.Observer;
            _entry = null;
            Volatile.Write(ref _state, AccelerometerSnapshot.Unavailable);
        }

        DisposeObserver(observer);
    }

    private void DisposeObserver(IDisposable? observer)
    {
        try
        {
            observer?.Dispose();
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "释放加速度计监听失败");
        }
    }

    private sealed class Entry
    {
        public int Users;
        public IDisposable? Observer;
        public AccelerometerSnapshot State = AccelerometerSnapshot.Unavailable;
    }
}
