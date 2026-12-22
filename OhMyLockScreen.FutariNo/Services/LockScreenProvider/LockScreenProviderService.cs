using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using OhMyLockScreen.Core.Abstractions.Services.LockScreenProvider;
using OhMyLockScreen.Core.Models.LockScreenProvider;
using OhMyLockScreen.FutariNo.Services.EditorWindow;
using Windows.ApplicationModel;

namespace OhMyLockScreen.FutariNo.Services.LockScreenProvider;

internal sealed class LockScreenProviderService(ILogger<LockScreenProviderService> logger)
    : ILockScreenProviderRpc, IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly LockScreenRegistryAccess _registry = new(
        Environment.Is64BitOperatingSystem
            ? [new LockScreenRegistryView(RegistryView.Registry64), new LockScreenRegistryView(RegistryView.Registry32)]
            : [new LockScreenRegistryView(RegistryView.Registry32)],
        @"Software\Microsoft\Windows\CurrentVersion\Lock Screen",
        "LockAppAumId");

    public Task<LockScreenProviderResponse> QueryLockScreenProviderAsync(
        string requestId,
        CancellationToken cancellationToken) =>
        ExecuteAsync(new(requestId, LockScreenProviderOperation.Query), cancellationToken);

    public Task<LockScreenProviderResponse> SetLockScreenProviderEnabledAsync(
        string requestId,
        bool enabled,
        CancellationToken cancellationToken) =>
        ExecuteAsync(new(requestId, enabled ? LockScreenProviderOperation.Enable : LockScreenProviderOperation.Disable),
            cancellationToken);

    public Task<LockScreenProviderResponse> RestartExplorerAsync(
        string requestId,
        CancellationToken cancellationToken) =>
        ExecuteAsync(new(requestId, LockScreenProviderOperation.RestartExplorer), cancellationToken);

    private async Task<LockScreenProviderResponse> ExecuteAsync(
        LockScreenProviderRequest request,
        CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Explorer restarts and Shell COM calls can block. Keep them off the RPC dispatcher.
            var response = await Task.Run(() => Execute(request), cancellationToken).ConfigureAwait(false);
            logger.Log(response.Success ? LogLevel.Information : LogLevel.Warning,
                "锁屏提供方操作 {Operation} 完成，成功 {Success}，需要重启资源管理器 {NeedsRestart}",
                request.Operation, response.Success, response.NeedsExplorerRestart);
            await LockScreenDiagnostics.TryWriteAsync(request, response).ConfigureAwait(false);
            return response;
        }
        finally
        {
            _gate.Release();
        }
    }

    private LockScreenProviderResponse Execute(LockScreenProviderRequest request)
    {
        try
        {
            return LockScreenProviderCommand.Execute(
                request,
                Package.Current.Id.FamilyName + "!App",
                _registry,
                OperatingSystem.IsWindowsVersionAtLeast(10, 0, LockScreenProviderProtocol.ExcludedKeyMinBuild),
                LockScreenEnvironment.Check,
                ShellExperienceDispatcherRecovery.TryRecover,
                LockScreenProcessRefresher.RestartExplorer);
        }
        catch (Exception exception)
        {
            return new(request.RequestId, false, false, null, exception.Message);
        }
    }

    public void Dispose() => _gate.Dispose();
}
