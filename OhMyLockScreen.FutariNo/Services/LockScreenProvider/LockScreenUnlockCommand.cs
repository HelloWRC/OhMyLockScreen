using System.ComponentModel;
using System.Diagnostics;
using OhMyLockScreen.Core.Models.LockScreenProvider;

namespace OhMyLockScreen.FutariNo.Services.LockScreenProvider;

internal static class LockScreenUnlockCommand
{
    internal static async Task TryAppendReceiveLatencyAsync(
        string directory,
        LockScreenProviderRequest request,
        long receivedTimestamp)
    {
        if (request.UnlockStartTimestamp is not long startTimestamp ||
            startTimestamp < 0 || startTimestamp > receivedTimestamp)
        {
            return;
        }

        // Stopwatch uses the same Windows performance counter in both processes.
        var elapsed = Stopwatch.GetElapsedTime(startTimestamp, receivedTimestamp);
        var line = FormattableString.Invariant(
            $"{DateTimeOffset.UtcNow:O} Transport=Rpc RequestId={request.RequestId} LatencyMs={elapsed.TotalMilliseconds:F3}");
        try
        {
            await File.AppendAllTextAsync(
                Path.Combine(directory, LockScreenProviderProtocol.UnlockLatencyFileName),
                line + Environment.NewLine);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    internal static LockScreenProviderResponse Execute(
        LockScreenProviderRequest request,
        LockAppHostGlobalUnlockSignal signal)
    {
        if (request.Operation != LockScreenProviderOperation.Unlock)
        {
            throw new InvalidOperationException("请求不是系统解锁操作。");
        }

        if (signal.TrySignal(out var errorCode))
        {
            return new LockScreenProviderResponse(request.RequestId, true, false, null, null);
        }

        var error = new Win32Exception(errorCode);
        return new LockScreenProviderResponse(
            request.RequestId,
            false,
            false,
            null,
            $"发送 LockAppHost 解锁事件失败：{error.Message}（Win32 {errorCode}）");
    }
}
