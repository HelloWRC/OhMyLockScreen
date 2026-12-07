using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using OhMyLockScreen.Abstractions.Services.Mcp;
using OhMyLockScreen.Models.Mcp;
using OhMyLockScreen.Shared.Models.Mcp;
using Windows.ApplicationModel;
using Windows.Storage;

namespace OhMyLockScreen.Services.Mcp;

internal sealed class NativeHostMcpHttpQueueController : IMcpHttpQueueController
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);

    public async Task<IMcpHttpQueueLease> OpenAsync(string urlPrefix, CancellationToken cancellationToken)
    {
        if (!McpHttpQueueProtocol.TryValidateLoopbackUrlPrefix(urlPrefix, out _))
        {
            throw new ArgumentException($"非法的 MCP 队列监听前缀: {urlPrefix}", nameof(urlPrefix));
        }

        var requestId = Guid.NewGuid().ToString("N");
        var queueName = McpHttpQueueProtocol.QueueNamePrefix + requestId;
        var directory = Path.Combine(ApplicationData.Current.LocalFolder.Path, McpHttpQueueProtocol.RequestDirectoryName);
        Directory.CreateDirectory(directory);
        var requestPath = Path.Combine(directory, requestId + McpHttpQueueProtocol.RequestFileExtension);

        var pipe = new NamedPipeServerStream(
            McpHttpQueueProtocol.PipePrefix + requestId,
            PipeDirection.InOut,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

        var leaseTransferred = false;
        try
        {
            var request = new McpHttpQueueRequest(requestId, queueName, urlPrefix);
            var json = JsonSerializer.Serialize(request, McpHttpQueueJsonContext.Default.McpHttpQueueRequest);
            await WriteAtomicAsync(requestPath, json, cancellationToken).ConfigureAwait(false);

            try
            {
                await FullTrustProcessLauncher.LaunchFullTrustProcessForCurrentAppAsync(
                    McpHttpQueueProtocol.ParameterGroupId);
            }
            catch (Exception exception)
            {
                NativeHostLaunchMonitor.ReportCurrentFailure(exception);
                throw;
            }
            cancellationToken.ThrowIfCancellationRequested();

            using var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            connectTimeout.CancelAfter(ConnectTimeout);
            await pipe.WaitForConnectionAsync(connectTimeout.Token).ConfigureAwait(false);

            var response = await McpHttpQueueProtocol.ReadMessageLineAsync(
                pipe,
                McpHttpQueueJsonContext.Default.McpHttpQueueResponse,
                connectTimeout.Token).ConfigureAwait(false)
                ?? throw new McpHttpQueueException("NativeHost 未返回 HTTP.sys 队列初始化结果。");

            if (!string.Equals(response.RequestId, requestId, StringComparison.Ordinal))
            {
                throw new McpHttpQueueException("NativeHost 返回了不匹配的 MCP 队列响应。");
            }

            if (!response.Success)
            {
                throw new McpHttpQueueException(
                    response.ErrorMessage ?? "NativeHost 创建 HTTP.sys 队列失败。",
                    response.Win32Error);
            }

            leaseTransferred = true;
            return new NativeHostMcpHttpQueueLease(pipe, queueName, urlPrefix);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException exception)
        {
            throw new McpHttpQueueException("等待 NativeHost 初始化 MCP HTTP.sys 队列超时。", innerException: exception);
        }
        catch (McpHttpQueueException)
        {
            throw;
        }
        catch (Exception exception) when (NativeHostLaunchMonitor.IsUntrustedMountPoint(exception))
        {
            throw new McpHttpQueueException(NativeHostLaunchMonitor.FormatFailureMessage(exception), innerException: exception);
        }
        catch (Exception exception)
        {
            throw new McpHttpQueueException($"启动 MCP HTTP.sys 队列控制器失败: {exception.Message}", innerException: exception);
        }
        finally
        {
            TryDeleteFile(requestPath);
            if (!leaseTransferred)
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private static async Task WriteAtomicAsync(string path, string content, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(path)
            ?? throw new InvalidOperationException("MCP 请求文件路径无效。");
        var temporaryPath = Path.Combine(directory, Path.GetRandomFileName());
        try
        {
            await File.WriteAllTextAsync(temporaryPath, content, new UTF8Encoding(false), cancellationToken)
                .ConfigureAwait(false);
            File.Move(temporaryPath, path, true);
        }
        finally
        {
            TryDeleteFile(temporaryPath);
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch
        {
        }
    }

    private sealed class NativeHostMcpHttpQueueLease(
        NamedPipeServerStream pipe,
        string queueName,
        string urlPrefix) : IMcpHttpQueueLease
    {
        private int _disposed;

        public string QueueName => queueName;

        public string UrlPrefix => urlPrefix;

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return ValueTask.CompletedTask;
            }

            return pipe.DisposeAsync();
        }
    }
}
