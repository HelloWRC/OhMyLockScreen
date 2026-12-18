using OhMyLockScreen.Abstractions.Services.Mcp;
using OhMyLockScreen.Core.Abstractions.Services.Mcp;
using OhMyLockScreen.Core.Models.Mcp;
using OhMyLockScreen.Core.Services.Rpc;
using OhMyLockScreen.Models.Mcp;

namespace OhMyLockScreen.Services.Mcp;

internal interface IMcpQueueConnectionEvents
{
    bool IsConnected { get; }
    event EventHandler? Connected;
    event EventHandler? Disconnected;
}

internal sealed class FutariNoMcpHttpQueueController(IMcpHttpQueueRpc rpc, RpcConnection connection)
    : IMcpHttpQueueController, IMcpQueueConnectionEvents
{
    public bool IsConnected => connection.IsConnected;

    public event EventHandler? Connected
    {
        add => connection.Connected += value;
        remove => connection.Connected -= value;
    }

    public event EventHandler? Disconnected
    {
        add => connection.Disconnected += value;
        remove => connection.Disconnected -= value;
    }

    public async Task<IMcpHttpQueueLease> OpenAsync(string urlPrefix, CancellationToken cancellationToken)
    {
        if (!McpHttpQueueProtocol.TryValidateLoopbackUrlPrefix(urlPrefix, out _))
        {
            throw new ArgumentException($"非法的 MCP 队列监听前缀: {urlPrefix}", nameof(urlPrefix));
        }

        var requestId = Guid.NewGuid().ToString("N");
        var request = new McpHttpQueueRequest(requestId, McpHttpQueueProtocol.QueueNamePrefix + requestId, urlPrefix);
        var lease = new QueueLease(rpc, request);
        var release = true;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            var response = await rpc.OpenMcpHttpQueueAsync(request, timeout.Token)
                .WaitAsync(timeout.Token).ConfigureAwait(false);
            timeout.Token.ThrowIfCancellationRequested();
            if (response is null || response.RequestId != requestId ||
                response.Success && (response.QueueName != request.QueueName || response.UrlPrefix != urlPrefix))
            {
                throw new McpHttpQueueException("FutariNo 返回了不匹配的 MCP 队列响应。");
            }

            release = false;
            if (!response.Success)
            {
                throw new McpHttpQueueException(
                    response.ErrorMessage ?? "FutariNo 创建 HTTP.sys 队列失败。", response.Win32Error);
            }

            return lease;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException exception)
        {
            throw new McpHttpQueueException("等待 FutariNo 初始化 MCP HTTP.sys 队列超时。", innerException: exception);
        }
        catch (McpHttpQueueException)
        {
            throw;
        }
        catch (Exception exception)
        {
            release = exception is not RpcUnavailableException;
            var message = FutariNoLaunchMonitor.IsUntrustedMountPoint(exception)
                ? FutariNoLaunchMonitor.FormatFailureMessage(exception)
                : $"启动 MCP HTTP.sys 队列控制器失败: {exception.Message}";
            throw new McpHttpQueueException(message, innerException: exception);
        }
        finally
        {
            // 调用方可能在宿主创建队列后、收到响应前取消。
            if (release)
            {
                await lease.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private sealed class QueueLease(IMcpHttpQueueRpc rpc, McpHttpQueueRequest request) : IMcpHttpQueueLease
    {
        private int _disposed;

        public string QueueName => request.QueueName;
        public string UrlPrefix => request.UrlPrefix;

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try
            {
                await rpc.CloseMcpHttpQueueAsync(request.RequestId, timeout.Token)
                    .WaitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (Exception error)
            {
                // 断开连接时由宿主统一回收仍持有的租约。
                System.Diagnostics.Debug.WriteLine(error);
            }
        }
    }
}
