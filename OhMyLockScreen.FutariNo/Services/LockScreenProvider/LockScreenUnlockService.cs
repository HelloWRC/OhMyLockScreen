using System.Diagnostics;
using Microsoft.Extensions.Logging;
using OhMyLockScreen.Core.Abstractions.Services.LockScreenProvider;
using OhMyLockScreen.Core.Models.LockScreenProvider;

namespace OhMyLockScreen.FutariNo.Services.LockScreenProvider;

internal sealed class LockScreenUnlockService(ILogger<LockScreenUnlockService> logger) : ILockScreenUnlockRpc
{
    private readonly LockAppHostGlobalUnlockSignal _signal = new();

    public async Task<LockScreenProviderResponse> RequestUnlockAsync(
        string requestId,
        long startTimestamp,
        CancellationToken cancellationToken)
    {
        var receivedTimestamp = Stopwatch.GetTimestamp();
        cancellationToken.ThrowIfCancellationRequested();
        var request = new LockScreenProviderRequest(requestId, LockScreenProviderOperation.Unlock)
        {
            UnlockStartTimestamp = startTimestamp
        };

        var response = LockScreenUnlockCommand.Execute(request, _signal);
        logger.Log(response.Success ? LogLevel.Information : LogLevel.Warning,
            "发送系统解锁事件，成功 {Success}，错误 {Error}", response.Success, response.Error);
        await LockScreenDiagnostics.TryWriteAsync(request, response, receivedTimestamp).ConfigureAwait(false);
        return response;
    }
}
