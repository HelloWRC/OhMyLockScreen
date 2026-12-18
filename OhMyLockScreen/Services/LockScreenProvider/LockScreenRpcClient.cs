using OhMyLockScreen.Core.Models.LockScreenProvider;
using Windows.Storage;

namespace OhMyLockScreen.Services.LockScreenProvider;

internal static class LockScreenRpcClient
{
    internal static async Task<LockScreenProviderResponse> InvokeAsync(
        LockScreenProviderOperation operation,
        Func<string, CancellationToken, Task<LockScreenProviderResponse>> invoke,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        var requestId = Guid.NewGuid().ToString("N");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var response = await invoke(requestId, deadline.Token).WaitAsync(deadline.Token).ConfigureAwait(false);
            if (response?.RequestId != requestId)
            {
                throw new InvalidDataException("锁屏服务返回了不匹配的响应。");
            }

            return response;
        }
        catch (Exception exception)
        {
            await TryWriteClientDiagnosticAsync(requestId, operation, exception).ConfigureAwait(false);
            if (exception is OperationCanceledException && deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException("等待锁屏服务响应超时。", exception);
            }

            throw;
        }
    }

    private static async Task TryWriteClientDiagnosticAsync(
        string requestId,
        LockScreenProviderOperation operation,
        Exception exception)
    {
        try
        {
            var directory = Path.Combine(
                ApplicationData.Current.LocalFolder.Path,
                LockScreenProviderProtocol.DiagnosticDirectoryName);
            Directory.CreateDirectory(directory);
            var diagnostic = string.Join(
                Environment.NewLine,
                $"TimeUtc={DateTimeOffset.UtcNow:O}",
                $"RequestId={requestId}",
                $"Operation={operation}",
                $"Exception={exception.GetType().FullName}",
                $"Message={exception.Message}");
            await File.WriteAllTextAsync(
                Path.Combine(directory, LockScreenProviderProtocol.ClientDiagnosticFileName),
                diagnostic).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Preserve the original RPC error when diagnostics are unavailable.
        }
    }
}
