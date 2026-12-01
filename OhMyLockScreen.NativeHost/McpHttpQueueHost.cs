using System.ComponentModel;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;
using OhMyLockScreen.Shared.Models.Mcp;
using Windows.ApplicationModel;
using Windows.Storage;

namespace OhMyLockScreen.NativeHost;

internal static class McpHttpQueueHost
{
    private static readonly TimeSpan PipeConnectTimeout = TimeSpan.FromSeconds(10);

    internal static async Task<int> RunAsync()
    {
        var directory = Path.Combine(ApplicationData.Current.LocalFolder.Path, McpHttpQueueProtocol.RequestDirectoryName);
        if (!Directory.Exists(directory))
        {
            return 2;
        }

        foreach (var requestFile in Directory.EnumerateFiles(directory, "*" + McpHttpQueueProtocol.RequestFileExtension))
        {
            var id = Path.GetFileNameWithoutExtension(requestFile);
            if (!McpHttpQueueProtocol.IsValidRequestId(id))
            {
                continue;
            }

            using var claimedStream = TryClaimRequestFile(requestFile);
            if (claimedStream is null)
            {
                continue;
            }

            return await HandleClaimedRequestAsync(directory, id, claimedStream).ConfigureAwait(false);
        }

        return 2;
    }

    private static async Task<int> HandleClaimedRequestAsync(string directory, string fileRequestId, FileStream requestStream)
    {
        McpHttpQueueRequest? request;
        try
        {
            using (requestStream)
            {
                request = await JsonSerializer.DeserializeAsync(
                    requestStream,
                    McpHttpQueueJsonContext.Default.McpHttpQueueRequest).ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is JsonException or IOException)
        {
            WriteDiagnostic(directory, $"读取 MCP 队列请求失败 ({fileRequestId}): {exception.Message}");
            return 1;
        }

        if (request is null ||
            !string.Equals(request.RequestId, fileRequestId, StringComparison.Ordinal) ||
            !McpHttpQueueProtocol.IsValidQueueName(request.QueueName) ||
            !McpHttpQueueProtocol.TryValidateLoopbackUrlPrefix(request.UrlPrefix, out _))
        {
            WriteDiagnostic(directory, $"拒绝了非法的 MCP 队列请求 ({fileRequestId})。");
            return 1;
        }

        var pipeName = AppContainerPipe.FindName(McpHttpQueueProtocol.PipeNamePrefix + request.RequestId);
        if (pipeName is null)
        {
            WriteDiagnostic(directory, $"未找到对应的包内命名管道: {McpHttpQueueProtocol.PipeNamePrefix}{request.RequestId}");
            return 2;
        }

        try
        {
            await using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            using (var connectTimeout = new CancellationTokenSource(PipeConnectTimeout))
            {
                await pipe.ConnectAsync(connectTimeout.Token).ConfigureAwait(false);
            }

            HttpSysQueueController? controller = null;
            try
            {
                var userSid = WindowsIdentity.GetCurrent().User?.Value
                    ?? throw new InvalidOperationException("无法读取当前用户的安全标识符。");
                var packageSid = HttpSysQueueController.DeriveAppContainerSid(Package.Current.Id.FamilyName);
                if (HttpSysQueueController.TryExtractPipeAppContainerSid(pipeName, out var pipeSid) &&
                    !string.Equals(pipeSid, packageSid, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException($"管道所属应用容器 SID ({pipeSid}) 与当前包 ({packageSid}) 不匹配。");
                }

                var sddl = HttpSysQueueController.BuildQueueSddl(userSid, packageSid);

                controller = await HttpSysQueueController.CreateAsync(request.QueueName, request.UrlPrefix, sddl)
                    .ConfigureAwait(false);

                var successResponse = new McpHttpQueueResponse(
                    request.RequestId,
                    true,
                    request.QueueName,
                    request.UrlPrefix,
                    null,
                    null);
                await McpHttpQueueProtocol.WriteMessageLineAsync(
                    pipe,
                    successResponse,
                    McpHttpQueueJsonContext.Default.McpHttpQueueResponse,
                    CancellationToken.None).ConfigureAwait(false);

                // Block cleanly until the UWP client closes the lease pipe on stop, exit, or crash.
                var buffer = new byte[64];
                while (await pipe.ReadAsync(buffer).ConfigureAwait(false) > 0)
                {
                }

                return 0;
            }
            catch (Exception exception)
            {
                var win32Error = exception is Win32Exception win32 ? win32.NativeErrorCode : (int?)null;
                WriteDiagnostic(directory, $"初始化 MCP HTTP.sys 队列失败 ({request.UrlPrefix}, Win32={win32Error}): {exception.Message}");
                await TrySendFailureResponseAsync(
                    pipe,
                    new McpHttpQueueResponse(
                        request.RequestId,
                        false,
                        request.QueueName,
                        request.UrlPrefix,
                        win32Error,
                        exception.Message)).ConfigureAwait(false);
                return 1;
            }
            finally
            {
                controller?.Dispose();
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            WriteDiagnostic(directory, $"MCP 队列控制器管道异常: {exception.Message}");
            return 1;
        }
    }

    private static FileStream? TryClaimRequestFile(string path)
    {
        try
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None, 4096, FileOptions.DeleteOnClose);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static async Task TrySendFailureResponseAsync(Stream pipe, McpHttpQueueResponse response)
    {
        try
        {
            await McpHttpQueueProtocol.WriteMessageLineAsync(
                pipe,
                response,
                McpHttpQueueJsonContext.Default.McpHttpQueueResponse,
                CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
        }
    }

    private static void WriteDiagnostic(string directory, string message)
    {
        try
        {
            Directory.CreateDirectory(directory);
            var logPath = Path.Combine(directory, McpHttpQueueProtocol.DiagnosticLogFileName);
            File.AppendAllText(logPath, $"{DateTimeOffset.UtcNow:O} {message}{Environment.NewLine}");
        }
        catch
        {
        }
    }
}
