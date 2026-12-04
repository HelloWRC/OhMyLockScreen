using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using OhMyLockScreen.Abstractions.Services.Update;
using OhMyLockScreen.Models.Update;
using Windows.Services.Store;
using Windows.System;

namespace OhMyLockScreen.Services.Update;

public sealed class WindowsStoreUpdateSource(ILogger<WindowsStoreUpdateSource> logger) : IStoreUpdateSource
{
    public static readonly Uri DefaultStorePageUri = new("ms-windows-store://pdp/?ProductId=9PNH2X9K2V25");

    public Uri StorePageUri => DefaultStorePageUri;

    public Task<bool> CanSilentlyDownloadUpdatesAsync(CancellationToken cancellationToken = default) =>
        Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return TryGetContext()?.CanSilentlyDownloadStorePackageUpdates ?? false;
            }
            catch (Exception exception) when (exception is COMException or InvalidOperationException or UnauthorizedAccessException)
            {
                logger.LogWarning(exception, "读取系统自动更新权限失败。");
                return false;
            }
        }, cancellationToken);

    public async Task<IStoreUpdatePackageBatch?> CheckUpdatesAsync(CancellationToken cancellationToken = default)
    {
        var updates = await Task.Run(async () =>
        {
            var context = TryGetContext()
                ?? throw new InvalidOperationException("无法初始化 Microsoft Store 上下文。");

            return await context.GetAppAndOptionalStorePackageUpdatesAsync()
                .AsTask(cancellationToken)
                .ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
        if (updates is not { Count: > 0 })
        {
            return null;
        }

        return new WindowsStoreUpdatePackageBatch(updates);
    }

    public async Task<StoreUpdateOperationState> DownloadUpdatesAsync(
        IStoreUpdatePackageBatch batch,
        IProgress<StoreUpdateDownloadProgress>? progress,
        CancellationToken cancellationToken = default)
    {
        var storeBatch = UnwrapBatch(batch);
        var result = await Task.Run(async () =>
        {
            var context = TryGetContext()
                ?? throw new InvalidOperationException("无法初始化 Microsoft Store 上下文。");

            var operation = context.TrySilentDownloadStorePackageUpdatesAsync(storeBatch.Updates);
            if (progress is not null)
            {
                operation.Progress = (_, status) => progress.Report(MapProgress(status));
            }

            return await operation.AsTask(cancellationToken).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
        return MapState(result.OverallState);
    }

    public async Task<StoreUpdateOperationState> DeployUpdatesAsync(
        IStoreUpdatePackageBatch batch,
        IProgress<StoreUpdateDownloadProgress>? progress,
        CancellationToken cancellationToken = default)
    {
        var storeBatch = UnwrapBatch(batch);
        var result = await Task.Run(async () =>
        {
            var context = TryGetContext()
                ?? throw new InvalidOperationException("无法初始化 Microsoft Store 上下文。");

            var operation = context.TrySilentDownloadAndInstallStorePackageUpdatesAsync(storeBatch.Updates);
            if (progress is not null)
            {
                operation.Progress = (_, status) => progress.Report(MapProgress(status));
            }

            return await operation.AsTask(cancellationToken).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
        return MapState(result.OverallState);
    }

    public async Task<bool> OpenStorePageAsync() => await Launcher.LaunchUriAsync(StorePageUri);

    private StoreContext? TryGetContext()
    {
        try
        {
            return StoreContext.GetDefault();
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "获取 Microsoft Store StoreContext 失败。");
            return null;
        }
    }

    private static WindowsStoreUpdatePackageBatch UnwrapBatch(IStoreUpdatePackageBatch batch)
    {
        ArgumentNullException.ThrowIfNull(batch);
        if (batch is WindowsStoreUpdatePackageBatch storeBatch)
        {
            return storeBatch;
        }

        throw new ArgumentException("无效的 Microsoft Store 更新包批次。", nameof(batch));
    }

    private static StoreUpdateDownloadProgress MapProgress(StorePackageUpdateStatus status)
    {
        var rawProgress = double.IsFinite(status.TotalDownloadProgress)
            ? Math.Clamp(status.TotalDownloadProgress, 0d, 1d)
            : 0d;
        var state = MapState(status.PackageUpdateState);
        var indeterminate = state == StoreUpdateOperationState.Pending ||
                            (state == StoreUpdateOperationState.Downloading &&
                             rawProgress <= 0d &&
                             status.PackageDownloadSizeInBytes == 0);
        return new StoreUpdateDownloadProgress(
            rawProgress,
            indeterminate,
            state,
            status.PackageBytesDownloaded,
            status.PackageDownloadSizeInBytes);
    }

    private static StoreUpdateOperationState MapState(StorePackageUpdateState state) => state switch
    {
        StorePackageUpdateState.Pending => StoreUpdateOperationState.Pending,
        StorePackageUpdateState.Downloading => StoreUpdateOperationState.Downloading,
        StorePackageUpdateState.Deploying => StoreUpdateOperationState.Deploying,
        StorePackageUpdateState.Completed => StoreUpdateOperationState.Completed,
        StorePackageUpdateState.Canceled => StoreUpdateOperationState.Canceled,
        StorePackageUpdateState.ErrorLowBattery => StoreUpdateOperationState.ErrorLowBattery,
        StorePackageUpdateState.ErrorWiFiRecommended => StoreUpdateOperationState.ErrorWiFiRecommended,
        StorePackageUpdateState.ErrorWiFiRequired => StoreUpdateOperationState.ErrorWiFiRequired,
        _ => StoreUpdateOperationState.OtherError
    };

    private sealed class WindowsStoreUpdatePackageBatch(IReadOnlyList<StorePackageUpdate> updates)
        : IStoreUpdatePackageBatch
    {
        public IReadOnlyList<StorePackageUpdate> Updates { get; } = updates;
        public int PackageCount => Updates.Count;
        public bool HasMandatoryUpdate { get; } = updates.Any(static update => update.Mandatory);
        public IReadOnlyList<string> PackageFamilyNames { get; } = updates
            .Select(static update => update.Package?.Id?.FamilyName ?? string.Empty)
            .Where(static name => !string.IsNullOrEmpty(name))
            .ToArray();
    }
}
