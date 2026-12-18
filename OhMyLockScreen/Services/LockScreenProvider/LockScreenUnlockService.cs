using System.Diagnostics;
using Microsoft.Extensions.Logging;
using OhMyLockScreen.Core.Abstractions.Services.LockScreenProvider;
using OhMyLockScreen.Core.Models.LockScreenProvider;
using OhMyLockScreen.Core.Services.Rpc;

namespace OhMyLockScreen.Services.LockScreenProvider;

public sealed class LockScreenUnlockService : ILockScreenUnlockService
{
    private static readonly TimeSpan UnlockTimeout = TimeSpan.FromSeconds(2);
    private readonly SettingsService _settings;
    private readonly ILockScreenUnlockRpc _unlock;
    private readonly ILogger<LockScreenUnlockService> _logger;
    private readonly Func<CancellationToken, Task> _ensureConnected;

    public LockScreenUnlockService(
        SettingsService settings,
        ILockScreenUnlockRpc unlock,
        ILogger<LockScreenUnlockService> logger,
        RpcConnection connection)
        : this(settings, unlock, logger, connection.EnsureConnectedAsync)
    {
    }

    internal LockScreenUnlockService(
        SettingsService settings,
        ILockScreenUnlockRpc unlock,
        ILogger<LockScreenUnlockService> logger,
        Func<CancellationToken, Task> ensureConnected)
    {
        _settings = settings;
        _unlock = unlock;
        _logger = logger;
        _ensureConnected = ensureConnected;
    }

    public Func<Task<bool>> PrepareUnlock()
    {
        if (_settings.Settings.CompatibilityUnlockMode)
        {
            return static () => Task.FromResult(false);
        }

        var preparation = PrepareConnectionAsync();
        // The timer and an early unload may both submit the same dismissal.
        var submission = new Lazy<Task<bool>>(() => SendAsync(Stopwatch.GetTimestamp(), preparation, default));
        return () => submission.Value;
    }

    public Task<bool> TryUnlockAsync(CancellationToken cancellationToken = default) =>
        SendAsync(Stopwatch.GetTimestamp(), null, cancellationToken);

    private async Task<bool> PrepareConnectionAsync()
    {
        try
        {
            using var timeout = new CancellationTokenSource(UnlockTimeout);
            await _ensureConnected(timeout.Token).WaitAsync(timeout.Token).ConfigureAwait(false);
            return true;
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "锁屏服务连接失败，将回退兼容解锁模式");
            return false;
        }
    }

    private async Task<bool> SendAsync(long startTimestamp, Task<bool>? preparation, CancellationToken cancellationToken)
    {
        if ((preparation != null && !await preparation.ConfigureAwait(false)) || _settings.Settings.CompatibilityUnlockMode)
        {
            return false;
        }

        try
        {
            var response = await LockScreenRpcClient.InvokeAsync(
                LockScreenProviderOperation.Unlock,
                (id, token) => _unlock.RequestUnlockAsync(id, startTimestamp, token),
                UnlockTimeout,
                cancellationToken).ConfigureAwait(false);
            if (!response.Success)
            {
                _logger.LogWarning("锁屏服务未能发送系统解锁事件：{Error}", response.Error ?? "未返回错误详情");
            }

            return response.Success;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("发送系统解锁事件已取消");
        }
        catch (Exception exception) when (exception is RpcUnavailableException || FutariNoLaunchMonitor.IsUntrustedMountPoint(exception))
        {
            _logger.LogWarning(exception, "锁屏服务不可用，将回退兼容解锁模式");
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "发送系统解锁事件失败");
        }

        // The system event may have been signaled before a lost reply. Never replay this call.
        return false;
    }
}
