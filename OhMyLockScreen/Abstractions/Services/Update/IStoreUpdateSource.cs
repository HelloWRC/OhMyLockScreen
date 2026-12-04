using OhMyLockScreen.Models.Update;

namespace OhMyLockScreen.Abstractions.Services.Update;

public interface IStoreUpdateSource
{
    Uri StorePageUri { get; }
    bool CanSilentlyDownloadUpdates();
    Task<IStoreUpdatePackageBatch?> CheckUpdatesAsync(CancellationToken cancellationToken = default);

    Task<StoreUpdateOperationState> DownloadUpdatesAsync(
        IStoreUpdatePackageBatch batch,
        IProgress<StoreUpdateDownloadProgress>? progress,
        CancellationToken cancellationToken = default);

    Task<StoreUpdateOperationState> DeployUpdatesAsync(
        IStoreUpdatePackageBatch batch,
        IProgress<StoreUpdateDownloadProgress>? progress,
        CancellationToken cancellationToken = default);

    Task<bool> OpenStorePageAsync();
}
