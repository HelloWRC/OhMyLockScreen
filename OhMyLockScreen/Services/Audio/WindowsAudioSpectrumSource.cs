using System.Diagnostics;
using OhMyLockScreen.Core.Abstractions.Services.Audio;
using OhMyLockScreen.Core.Models.Audio;
using OhMyLockScreen.Core.Services.Rpc;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Core;

namespace OhMyLockScreen.Services.Audio;

public sealed class WindowsAudioSpectrumSource : IAudioSpectrumSource, IDisposable
{
    private readonly IAudioSpectrumRpc _rpc;
    private readonly RpcConnection _connection;
    private readonly object _sync = new();
    private Task _capture = Task.CompletedTask;
    private volatile bool _suspended;
    private bool _waitingForConnection;

    public WindowsAudioSpectrumSource(IAudioSpectrumRpc rpc, RpcConnection connection)
    {
        _rpc = rpc;
        _connection = connection;
        _connection.Disconnected += OnDisconnected;
        _connection.Connected += OnConnected;
        CoreApplication.Suspending += OnSuspending;
        CoreApplication.Resuming += OnResuming;
    }

    public bool IsSuspended => _suspended;
    public event EventHandler? Changed;

    public Task CaptureAsync(Action<AudioSpectrumSnapshot> publish, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            if (_suspended)
            {
                throw new OperationCanceledException("应用正在挂起。", cancellationToken);
            }

            _waitingForConnection = false;
            return _capture = CaptureCoreAsync(publish, cancellationToken);
        }
    }

    private async Task CaptureCoreAsync(Action<AudioSpectrumSnapshot> publish, CancellationToken cancellationToken)
    {
        while (true)
        {
            var receivedFrame = false;
            try
            {
                await AudioHostSpectrumClient.CaptureAsync(_rpc, frame =>
                {
                    receivedFrame = true;
                    publish(frame);
                }, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                cancellationToken.ThrowIfCancellationRequested();
                // 控制连接仍在线时，只重建中断的数据流。未收到首帧就失败则等待下一次业务请求。
                if (receivedFrame && _connection.IsConnected && exception is not RpcUnavailableException)
                {
                    publish(AudioSpectrumSnapshot.Unavailable);
                    continue;
                }

                lock (_sync)
                {
                    _waitingForConnection = true;
                }

                throw new AudioSpectrumSubscriptionException(exception);
            }
        }
    }

    private void OnDisconnected(object? sender, EventArgs args)
    {
        lock (_sync)
        {
            _waitingForConnection = true;
        }
    }

    private void OnConnected(object? sender, EventArgs args)
    {
        lock (_sync)
        {
            if (!_waitingForConnection)
            {
                return;
            }

            _waitingForConnection = false;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private async void OnSuspending(object? sender, SuspendingEventArgs args)
    {
        var deferral = args.SuspendingOperation.GetDeferral();
        try
        {
            Task capture;
            lock (_sync)
            {
                _suspended = true;
                capture = _capture;
            }

            Changed?.Invoke(this, EventArgs.Empty);
            await capture.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            Debug.WriteLine(exception);
        }
        finally
        {
            deferral.Complete();
        }
    }

    private void OnResuming(object? sender, object args)
    {
        _suspended = false;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        _connection.Disconnected -= OnDisconnected;
        _connection.Connected -= OnConnected;
        CoreApplication.Suspending -= OnSuspending;
        CoreApplication.Resuming -= OnResuming;
    }
}
