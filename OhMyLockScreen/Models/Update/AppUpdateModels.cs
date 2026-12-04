namespace OhMyLockScreen.Models.Update;

public enum AppUpdateStatus
{
    Idle,
    Checking,
    UpToDate,
    UpdateAvailable,
    Downloading,
    ReadyToInstall,
    Deploying,
    Failed
}

public enum StoreUpdateOperationState
{
    Pending,
    Downloading,
    Deploying,
    Completed,
    Canceled,
    OtherError,
    ErrorLowBattery,
    ErrorWiFiRecommended,
    ErrorWiFiRequired
}

public readonly record struct StoreUpdateDownloadProgress(
    double Progress,
    bool IsIndeterminate,
    StoreUpdateOperationState State,
    ulong BytesDownloaded,
    ulong TotalBytes);

public interface IStoreUpdatePackageBatch
{
    int PackageCount { get; }
    bool HasMandatoryUpdate { get; }
    IReadOnlyList<string> PackageFamilyNames { get; }
}

public sealed record AppUpdateSnapshot(
    AppUpdateStatus Status,
    bool CanAutoUpdate,
    bool IsCapabilityKnown,
    bool IsMandatory,
    double DownloadProgress,
    bool IsProgressIndeterminate,
    ulong BytesDownloaded,
    ulong TotalBytes,
    string? LastError,
    bool CanRetryDownload,
    bool CanRetryDeploy);

public enum AppUpdateNotificationKind
{
    UpToDate,
    CheckFailed,
    StoreLaunchFailed
}

public sealed record AppUpdateNotification(
    AppUpdateNotificationKind Kind,
    string Title,
    string Message);
