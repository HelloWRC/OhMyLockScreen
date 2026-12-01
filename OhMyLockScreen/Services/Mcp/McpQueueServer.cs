using System.ComponentModel;
using Microsoft.Extensions.Logging;
using OhMyLockScreen.Models.Mcp;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Networking.HttpServer;

namespace OhMyLockScreen.Services.Mcp;

internal delegate Task McpHttpRequestHandler(McpHttpContext context);

internal sealed class McpQueueServer(string queueName, McpHttpRequestHandler handler, ILogger<McpQueueServer> logger) : IDisposable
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

                var request = McpQueueRequestReader.Receive(queue, ref buffer);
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

    private async Task DispatchAsync(HANDLE queue, McpQueueRequest request, CancellationToken stopping)
    {
        try
        {
            using var client = new McpQueueRequestLifetime(queue, request, stopping);
            var response = new McpQueueResponse(queue, request.Id);
            var context = new McpHttpContext(request, response, client.RequestAborted, client.Abort);
            try
            {
                await handler(context).ConfigureAwait(false);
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
                    response.StatusCode = exception is McpHttpRequestException httpException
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
            logger.LogDebug(exception, "MCP 队列请求 {RequestId} 已中止", request.Id);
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
            _stopping.Cancel();
            if (!_queue.IsNull)
            {
                Check(PInvoke.HttpShutdownRequestQueue((HANDLE)(nint)_queue));
            }
        }

        return _worker?.WaitAsync(cancellationToken) ?? Task.CompletedTask;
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
