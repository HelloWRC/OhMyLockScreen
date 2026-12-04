using OhMyLockScreen.Models.Update;

namespace OhMyLockScreen.Abstractions.Services.Update;

public interface IAppUpdateService
{
    AppUpdateSnapshot CurrentState { get; }
    bool HasPendingDeploy { get; }

    event EventHandler<AppUpdateSnapshot>? StateChanged;
    event EventHandler<AppUpdateNotification>? NotificationRaised;

    Task<bool> RefreshSystemCapabilityAsync(CancellationToken cancellationToken = default);
    Task NotifyEditorOpenedAsync();
    Task CheckForUpdatesAsync(bool isManual = true, CancellationToken cancellationToken = default);
    Task DownloadAvailableUpdatesAsync(CancellationToken cancellationToken = default);
    Task DeployDownloadedUpdatesAsync(CancellationToken cancellationToken = default);
    Task TryRequestDeployOnEditorClosingAsync(TimeSpan waitTimeout);
    Task<bool> OpenStorePageAsync();
}
