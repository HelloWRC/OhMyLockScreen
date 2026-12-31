using System.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OhMyLockScreen.Shared.Models.Http;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Networking.HttpServer;

namespace OhMyLockScreen.Services.Http;

internal sealed class HttpQueueServer(
    string queueName,
    IServiceScopeFactory scopes,
    Func<LocalHttpContext, Task> handler,
    ILogger<HttpQueueServer> logger) : IDisposable
{
    private readonly CancellationTokenSource _stopping = new();
    private HTTP_REQUEST_QUEUE_HANDLE _queue;
    private Task? _worker;
    private bool _initialized;
    private bool _disposed;

    public unsafe void Start()
    {
        var version = new HTTPAPI_VERSION { HttpApiMajorVersion = 2 };
        Check(PInvoke.HttpInitialize(version, HTTP_INITIALIZE.HTTP_INITIALIZE_SERVER, null));
        _initialized = true;
        fixed (char* name = queueName)
        {
            HTTP_REQUEST_QUEUE_HANDLE handle;
            const uint openExisting = 1;
            Check(PInvoke.HttpCreateRequestQueue(version, name, null, openExisting, &handle));
            _queue = handle;
        }

        _worker = Task.Run(() => ConsumeAsync(_stopping.Token));
    }

    private async Task ConsumeAsync(CancellationToken stopping)
    {
        // A pending streaming response must leave room for other requests.
        const int maxConcurrentRequests = 32;
        var pending = new List<Task>();
        var buffer = new byte[16 * 1024];
        var queue = (HANDLE)(nint)_queue;
        try
        {
            while (!stopping.IsCancellationRequested)
            {
                pending.RemoveAll(task => task.IsCompletedSuccessfully);
                if (pending.Count >= maxConcurrentRequests)
                {
                    await (await Task.WhenAny(pending).ConfigureAwait(false)).ConfigureAwait(false);
                    continue;
                }

                var request = HttpQueueRequestReader.Receive(queue, ref buffer);
                if (request is not null)
                {
                    pending.Add(Task.Run(() => DispatchAsync(queue, request, stopping)));
                }
            }
        }
        catch (Exception) when (stopping.IsCancellationRequested)
        {
        }
        finally
        {
            await Task.WhenAll(pending).ConfigureAwait(false);
        }
    }

    private async Task DispatchAsync(HANDLE queue, LocalHttpRequest request, CancellationToken stopping)
    {
        try
        {
            using var client = new HttpQueueRequestLifetime(queue, request, stopping);
            var response = new HttpQueueResponse(queue, request.Id);

            try
            {
                await using (var scope = scopes.CreateAsyncScope())
                {
                    var context = new LocalHttpContext(request, response, scope.ServiceProvider, client.RequestAborted, client.Abort);
                    await handler(context).ConfigureAwait(false);
                }

                client.RequestAborted.ThrowIfCancellationRequested();
                response.Complete();
            }
            catch (Exception exception)
            {
                if (client.RequestAborted.IsCancellationRequested || response.HasStarted)
                {
                    client.Abort();
                }
                else
                {
                    response.StatusCode = exception is LocalHttpRequestException httpException
                        ? httpException.StatusCode
                        : 500;
                    response.Headers.Clear();
                    response.Headers.ContentLength = 0;
                    response.Complete();
                }

                throw;
            }
        }
        catch (Exception exception)
        {
            CancelRequest(queue, request.Id);
            logger.LogDebug("HTTP 队列请求 {RequestId} 已中止，异常类型 {ErrorType}", request.Id, exception.GetType().Name);
        }
    }

    internal static unsafe void CancelRequest(HANDLE queue, ulong requestId) =>
        _ = PInvoke.HttpCancelHttpRequest(queue, requestId, null);

    internal static void Check(uint error)
    {
        if (error != 0)
        {
            throw new Win32Exception((int)error);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        if (!_stopping.IsCancellationRequested)
        {
            // 取消回调由插件提供，不能阻塞队列关闭或在宿主生命周期锁内执行。
            _ = CancelRequestsAsync();
            if (!_queue.IsNull)
            {
                Check(PInvoke.HttpShutdownRequestQueue((HANDLE)(nint)_queue));
            }
        }

        return _worker?.WaitAsync(cancellationToken) ?? Task.CompletedTask;
    }

    private async Task CancelRequestsAsync()
    {
        try
        {
            await _stopping.CancelAsync().ConfigureAwait(false);
        }
        catch (AggregateException)
        {
            logger.LogWarning("HTTP 请求取消回调执行失败");
        }
    }

    public unsafe void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            StopAsync(CancellationToken.None).GetAwaiter().GetResult();
        }
        finally
        {
            if (!_queue.IsNull)
            {
                PInvoke.HttpCloseRequestQueue(_queue);
            }

            if (_initialized)
            {
                PInvoke.HttpTerminate(HTTP_INITIALIZE.HTTP_INITIALIZE_SERVER, null);
            }

            _stopping.Dispose();
        }
    }
}
