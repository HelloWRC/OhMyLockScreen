using System.Runtime.InteropServices;
using OhMyLockScreen.Shared.Models.Http;
using Windows.Win32;
using Windows.Win32.Foundation;

namespace OhMyLockScreen.Services.Http;

internal sealed unsafe class HttpQueueRequestLifetime : IDisposable
{
    private readonly HANDLE _queue;
    private readonly ulong _requestId;
    private readonly CancellationTokenSource _aborted;
    private readonly EventWaitHandle _completed = new(false, EventResetMode.ManualReset);
    private readonly NativeOverlapped* _operation;
    private readonly RegisteredWaitHandle? _wait;
    private readonly bool _pending;

    public HttpQueueRequestLifetime(HANDLE queue, LocalHttpRequest request, CancellationToken stopping)
    {
        _queue = queue;
        _requestId = request.Id;
        _aborted = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        RequestAborted = _aborted.Token;
        _operation = (NativeOverlapped*)NativeMemory.AllocZeroed((nuint)sizeof(NativeOverlapped));
        _operation->EventHandle = _completed.SafeWaitHandle.DangerousGetHandle();
        try
        {
            var error = PInvoke.HttpWaitForDisconnectEx(queue, request.ConnectionId, 0, _operation);
            if (error == 997) // ERROR_IO_PENDING
            {
                _pending = true;
                _wait = ThreadPool.RegisterWaitForSingleObject(_completed,
                    (_, _) => _ = _aborted.CancelAsync(), null, Timeout.Infinite, true);
            }
            else
            {
                HttpQueueServer.Check(error);
                _aborted.Cancel();
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public CancellationToken RequestAborted { get; }

    public void Abort()
    {
        HttpQueueServer.CancelRequest(_queue, _requestId);
        _ = _aborted.CancelAsync();
    }

    public void Dispose()
    {
        if (_wait is not null)
        {
            using var unregistered = new ManualResetEvent(false);
            if (_wait.Unregister(unregistered)) unregistered.WaitOne();
        }

        if (_pending)
        {
            // CancelIoEx returns before the kernel has finished using OVERLAPPED.
            PInvoke.CancelIoEx(_queue, _operation);
            _completed.WaitOne();
        }

        NativeMemory.Free(_operation);
        _completed.Dispose();
        _aborted.Dispose();
    }
}
