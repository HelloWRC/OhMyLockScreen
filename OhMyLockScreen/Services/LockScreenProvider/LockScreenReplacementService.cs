using OhMyLockScreen.Shared.Models.LockScreenProvider;

namespace OhMyLockScreen.Services.LockScreenProvider;

public sealed class LockScreenReplacementService(ILockScreenHelperClient client)
{
    public async Task<bool> IsEnabledAsync() => (await QueryAsync().ConfigureAwait(false)).IsEnabled;

    public Task<LockScreenProviderResponse> QueryAsync() => ExecuteAsync(LockScreenProviderOperation.Query);

    public Task<LockScreenProviderResponse> SetEnabledAsync(bool enabled) =>
        ExecuteAsync(enabled ? LockScreenProviderOperation.Enable : LockScreenProviderOperation.Disable);

    public Task RestartExplorerAsync() => ExecuteAsync(LockScreenProviderOperation.RestartExplorer);

    private async Task<LockScreenProviderResponse> ExecuteAsync(LockScreenProviderOperation operation)
    {
        var response = await client.ExecuteAsync(operation).ConfigureAwait(false);
        if (!response.Success && (operation != LockScreenProviderOperation.Enable || response.EnableWarning == null))
        {
            throw new InvalidOperationException(response.Error ?? "锁屏辅助进程未能完成请求。");
        }

        return response;
    }
}
