using OhMyLockScreen.Core.Abstractions.Services.LockScreenProvider;
using OhMyLockScreen.Core.Models.LockScreenProvider;

namespace OhMyLockScreen.Services.LockScreenProvider;

public sealed class LockScreenReplacementService(ILockScreenProviderRpc provider)
{
    private static readonly TimeSpan ResponseTimeout = TimeSpan.FromSeconds(10);

    public async Task<bool> IsEnabledAsync() => (await QueryAsync().ConfigureAwait(false)).IsEnabled;

    public Task<LockScreenProviderResponse> QueryAsync() =>
        ExecuteAsync(LockScreenProviderOperation.Query, provider.QueryLockScreenProviderAsync);

    public Task<LockScreenProviderResponse> SetEnabledAsync(bool enabled) =>
        ExecuteAsync(enabled ? LockScreenProviderOperation.Enable : LockScreenProviderOperation.Disable,
            (id, token) => provider.SetLockScreenProviderEnabledAsync(id, enabled, token));

    public Task RestartExplorerAsync() =>
        ExecuteAsync(LockScreenProviderOperation.RestartExplorer, provider.RestartExplorerAsync);

    private static async Task<LockScreenProviderResponse> ExecuteAsync(
        LockScreenProviderOperation operation,
        Func<string, CancellationToken, Task<LockScreenProviderResponse>> invoke)
    {
        var response = await LockScreenRpcClient.InvokeAsync(operation, invoke, ResponseTimeout).ConfigureAwait(false);
        if (!response.Success && (operation != LockScreenProviderOperation.Enable || response.EnableWarning == null))
        {
            throw new InvalidOperationException(response.Error ?? "锁屏服务未能完成请求。");
        }

        return response;
    }
}
