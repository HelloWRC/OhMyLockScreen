using Microsoft.Extensions.Logging;
using OhMyLockScreen.Abstractions.Services.Update;
using OhMyLockScreen.Models.Update;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;

namespace OhMyLockScreen.Services.Update;

public sealed class AppUpdateService : IAppUpdateService, IDisposable
{
    private const int StoreLicenseMissingHResult = unchecked((int)0x803F6107);

    private readonly IStoreUpdateSource _source;
    private readonly SettingsService _settingsService;
    private readonly ISceneService? _sceneService;
    private readonly ILogger<AppUpdateService> _logger;
    private readonly object _sync = new();
    private readonly SemaphoreSlim _operationGate = new(1, 1);

    private AppUpdateSnapshot _currentState;
    private IStoreUpdatePackageBatch? _availableBatch;
    private IStoreUpdatePackageBatch? _readyBatch;
    private bool _isMandatory;
    private bool _deploySubmittedForReadyBatch;
    private TaskCompletionSource<bool>? _inFlightCapabilityRefresh;
    private TaskCompletionSource? _inFlightCheckDone;
    private bool _promoteInFlightCheckToManual;
    private bool _disposed;

    public AppUpdateService(
        IStoreUpdateSource source,
        SettingsService settingsService,
        ISceneService? sceneService,
        ILogger<AppUpdateService> logger)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _sceneService = sceneService;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _currentState = new AppUpdateSnapshot(
            AppUpdateStatus.Idle,
            CanAutoUpdate: false,
            IsCapabilityKnown: false,
            IsMandatory: false,
            DownloadProgress: 0,
            IsProgressIndeterminate: false,
            BytesDownloaded: 0,
            TotalBytes: 0,
            LastError: null,
            CanRetryDownload: false,
            CanRetryDeploy: false);
    }

    public AppUpdateSnapshot CurrentState
    {
        get
        {
            lock (_sync)
            {
                return _currentState;
            }
        }
    }

    public bool HasPendingDeploy
    {
        get
        {
            lock (_sync)
            {
                return _readyBatch is not null &&
                       !_deploySubmittedForReadyBatch &&
                       _currentState.Status == AppUpdateStatus.ReadyToInstall;
            }
        }
    }

    public event EventHandler<AppUpdateSnapshot>? StateChanged;
    public event EventHandler<AppUpdateNotification>? NotificationRaised;

    public Task<bool> RefreshSystemCapabilityAsync(CancellationToken cancellationToken = default)
    {
        TaskCompletionSource<bool>? refreshOwner = null;
        Task<bool> refreshTask;
        lock (_sync)
        {
            if (_disposed)
            {
                return Task.FromResult(false);
            }

            if (_inFlightCapabilityRefresh is not null)
            {
                refreshTask = _inFlightCapabilityRefresh.Task;
            }
            else
            {
                refreshOwner = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _inFlightCapabilityRefresh = refreshOwner;
                refreshTask = refreshOwner.Task;
            }
        }

        if (refreshOwner is not null)
        {
            _ = ExecuteRefreshSystemCapabilityAsync(refreshOwner);
        }

        return cancellationToken.CanBeCanceled
            ? refreshTask.WaitAsync(cancellationToken)
            : refreshTask;
    }

    public async Task NotifyEditorOpenedAsync()
    {
        if (!await RefreshSystemCapabilityAsync().ConfigureAwait(false) || !_settingsService.Settings.AutoCheckUpdates)
        {
            return;
        }

        lock (_sync)
        {
            if (_disposed ||
                _inFlightCheckDone is not null ||
                _currentState.Status is AppUpdateStatus.Checking or AppUpdateStatus.Downloading
                    or AppUpdateStatus.Deploying or AppUpdateStatus.ReadyToInstall)
            {
                return;
            }
        }

        await CheckForUpdatesAsync(isManual: false).ConfigureAwait(false);
    }

    public async Task CheckForUpdatesAsync(bool isManual = true, CancellationToken cancellationToken = default)
    {
        Task? existingCheckTask;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            if (_inFlightCheckDone is not null)
            {
                if (isManual)
                {
                    _promoteInFlightCheckToManual = true;
                }

                existingCheckTask = _inFlightCheckDone.Task;
            }
            else if (_currentState.Status is AppUpdateStatus.Downloading or AppUpdateStatus.Deploying)
            {
                return;
            }
            else
            {
                existingCheckTask = null;
            }
        }

        if (existingCheckTask is not null)
        {
            await existingCheckTask.WaitAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        if (!await RefreshSystemCapabilityAsync(cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        TaskCompletionSource? checkDone = null;

        try
        {
            AppUpdateSnapshot checkingSnapshot;
            lock (_sync)
            {
                if (_disposed || _currentState.Status is AppUpdateStatus.Downloading or AppUpdateStatus.Deploying)
                {
                    return;
                }

                _promoteInFlightCheckToManual = isManual;
                checkDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _inFlightCheckDone = checkDone;
                PublishStateLocked(_currentState with
                {
                    Status = AppUpdateStatus.Checking,
                    IsMandatory = false,
                    DownloadProgress = 0,
                    IsProgressIndeterminate = false,
                    BytesDownloaded = 0,
                    TotalBytes = 0,
                    LastError = null,
                    CanRetryDownload = false,
                    CanRetryDeploy = false
                }, out checkingSnapshot);
            }

            RaiseStateChanged(checkingSnapshot);

            IStoreUpdatePackageBatch? discoveredBatch;
            try
            {
                discoveredBatch = await _source.CheckUpdatesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                ResetCheckCanceled();
                throw;
            }
            catch (Exception exception)
            {
                HandleCheckFailure(exception);
                return;
            }

            IStoreUpdatePackageBatch? batchToDownload = null;
            var deployImmediately = false;
            var isMandatory = false;
            AppUpdateSnapshot? transitionSnapshot = null;
            AppUpdateNotification? notificationToRaise = null;

            lock (_sync)
            {
                if (_disposed)
                {
                    return;
                }

                var effectiveManual = isManual || _promoteInFlightCheckToManual;
                _promoteInFlightCheckToManual = false;

                if (discoveredBatch is null || discoveredBatch.PackageCount == 0)
                {
                    _availableBatch = null;
                    _readyBatch = null;
                    _isMandatory = false;
                    _deploySubmittedForReadyBatch = false;
                    PublishStateLocked(_currentState with
                    {
                        Status = AppUpdateStatus.UpToDate,
                        IsMandatory = false,
                        DownloadProgress = 0,
                        IsProgressIndeterminate = false,
                        BytesDownloaded = 0,
                        TotalBytes = 0,
                        LastError = null,
                        CanRetryDownload = false,
                        CanRetryDeploy = false
                    }, out transitionSnapshot);
                    if (effectiveManual)
                    {
                        notificationToRaise = new AppUpdateNotification(
                            AppUpdateNotificationKind.UpToDate,
                            "检查更新",
                            "当前已是最新版本。");
                    }
                }
                else
                {
                    isMandatory = discoveredBatch.HasMandatoryUpdate;
                    _availableBatch = discoveredBatch;
                    _readyBatch = null;
                    _isMandatory = isMandatory;
                    _deploySubmittedForReadyBatch = false;

                    if (isMandatory || _settingsService.Settings.AutoDownloadUpdates)
                    {
                        batchToDownload = discoveredBatch;
                        deployImmediately = isMandatory;
                        PublishStateLocked(_currentState with
                        {
                            Status = AppUpdateStatus.Downloading,
                            IsMandatory = isMandatory,
                            DownloadProgress = 0,
                            IsProgressIndeterminate = true,
                            BytesDownloaded = 0,
                            TotalBytes = 0,
                            LastError = null,
                            CanRetryDownload = false,
                            CanRetryDeploy = false
                        }, out transitionSnapshot);
                    }
                    else
                    {
                        PublishStateLocked(_currentState with
                        {
                            Status = AppUpdateStatus.UpdateAvailable,
                            IsMandatory = false,
                            DownloadProgress = 0,
                            IsProgressIndeterminate = false,
                            BytesDownloaded = 0,
                            TotalBytes = 0,
                            LastError = null,
                            CanRetryDownload = false,
                            CanRetryDeploy = false
                        }, out transitionSnapshot);
                    }
                }
            }

            if (transitionSnapshot is not null)
            {
                RaiseStateChanged(transitionSnapshot);
            }

            if (notificationToRaise is not null)
            {
                RaiseNotification(notificationToRaise);
            }

            CompleteInFlightCheck(ref checkDone);

            if (batchToDownload is not null)
            {
                await ExecuteDownloadWithGateHeldAsync(
                        batchToDownload,
                        isMandatory,
                        deployImmediately,
                        alreadyPublishedStart: true,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        finally
        {
            CompleteInFlightCheck(ref checkDone);
            _operationGate.Release();
        }
    }

    public async Task DownloadAvailableUpdatesAsync(CancellationToken cancellationToken = default)
    {
        IStoreUpdatePackageBatch? batch;
        bool isMandatory;
        lock (_sync)
        {
            if (_disposed ||
                _availableBatch is null ||
                _currentState.Status is not (AppUpdateStatus.UpdateAvailable or AppUpdateStatus.Failed) ||
                (_currentState.Status == AppUpdateStatus.Failed && !_currentState.CanRetryDownload))
            {
                return;
            }

            batch = _availableBatch;
            isMandatory = _isMandatory;
        }

        await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await ExecuteDownloadWithGateHeldAsync(
                    batch,
                    isMandatory,
                    deployImmediately: isMandatory,
                    alreadyPublishedStart: false,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            _operationGate.Release();
        }
    }

    public async Task DeployDownloadedUpdatesAsync(CancellationToken cancellationToken = default)
    {
        IStoreUpdatePackageBatch? batch;
        bool isMandatory;
        lock (_sync)
        {
            if (_disposed ||
                _readyBatch is null ||
                _currentState.Status is not (AppUpdateStatus.ReadyToInstall or AppUpdateStatus.Failed) ||
                (_currentState.Status == AppUpdateStatus.Failed && !_currentState.CanRetryDeploy))
            {
                return;
            }

            batch = _readyBatch;
            isMandatory = _isMandatory;
        }

        await _operationGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            await ExecuteDeployWithGateHeldAsync(batch, isMandatory, note: "应用更新部署")
                .ConfigureAwait(false);
        }
        finally
        {
            _operationGate.Release();
        }
    }

    public async Task TryRequestDeployOnEditorClosingAsync(TimeSpan waitTimeout)
    {
        IStoreUpdatePackageBatch? batch;
        AppUpdateSnapshot deployingSnapshot;
        lock (_sync)
        {
            if (_disposed ||
                _readyBatch is null ||
                _deploySubmittedForReadyBatch ||
                _currentState.Status != AppUpdateStatus.ReadyToInstall)
            {
                return;
            }

            _deploySubmittedForReadyBatch = true;
            batch = _readyBatch;
            PublishStateLocked(_currentState with
            {
                Status = AppUpdateStatus.Deploying,
                IsProgressIndeterminate = true,
                LastError = null,
                CanRetryDownload = false,
                CanRetryDeploy = false
            }, out deployingSnapshot);
        }

        RaiseStateChanged(deployingSnapshot);
        FlushApplicationStateSafely("关闭编辑器并部署更新");

        var enteredDeployingTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var progress = new DirectProgress<StoreUpdateDownloadProgress>(status =>
        {
            if (status.State is StoreUpdateOperationState.Deploying or StoreUpdateOperationState.Completed)
            {
                enteredDeployingTcs.TrySetResult();
            }
        });

        var trackedDeployTask = TrackClosingDeployAsync(batch, progress);
        var timeoutTask = waitTimeout > TimeSpan.Zero ? Task.Delay(waitTimeout) : Task.CompletedTask;
        await Task.WhenAny(trackedDeployTask, enteredDeployingTcs.Task, timeoutTask).ConfigureAwait(false);
    }

    public async Task<bool> OpenStorePageAsync()
    {
        try
        {
            var launched = await _source.OpenStorePageAsync().ConfigureAwait(false);
            if (!launched)
            {
                RaiseNotification(new AppUpdateNotification(
                    AppUpdateNotificationKind.StoreLaunchFailed,
                    "无法打开 Microsoft Store",
                    "请手动打开 Microsoft Store 检查应用更新。"));
            }

            return launched;
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "打开 Microsoft Store 更新页面失败。");
            RaiseNotification(new AppUpdateNotification(
                AppUpdateNotificationKind.StoreLaunchFailed,
                "无法打开 Microsoft Store",
                FormatExceptionMessage("打开商店", exception)));
            return false;
        }
    }

    private async Task ExecuteDownloadWithGateHeldAsync(
        IStoreUpdatePackageBatch batch,
        bool isMandatory,
        bool deployImmediately,
        bool alreadyPublishedStart,
        CancellationToken cancellationToken)
    {
        if (!alreadyPublishedStart)
        {
            AppUpdateSnapshot? startingSnapshot = null;
            lock (_sync)
            {
                if (_disposed ||
                    !ReferenceEquals(_availableBatch, batch) ||
                    _currentState.Status is not (AppUpdateStatus.UpdateAvailable or AppUpdateStatus.Failed))
                {
                    return;
                }

                PublishStateLocked(_currentState with
                {
                    Status = AppUpdateStatus.Downloading,
                    IsMandatory = isMandatory,
                    DownloadProgress = 0,
                    IsProgressIndeterminate = true,
                    BytesDownloaded = 0,
                    TotalBytes = 0,
                    LastError = null,
                    CanRetryDownload = false,
                    CanRetryDeploy = false
                }, out startingSnapshot);
            }

            if (startingSnapshot is not null)
            {
                RaiseStateChanged(startingSnapshot);
            }
        }

        var lastPercent = -1;
        var lastIndeterminate = true;
        var lastState = StoreUpdateOperationState.Pending;
        var progress = new DirectProgress<StoreUpdateDownloadProgress>(update =>
        {
            var clamped = double.IsFinite(update.Progress) ? Math.Clamp(update.Progress, 0d, 1d) : 0d;
            var percent = (int)Math.Clamp(Math.Round(clamped * 100d, MidpointRounding.AwayFromZero), 0, 100);
            AppUpdateSnapshot? snapshotToPublish = null;

            lock (_sync)
            {
                if (_disposed || _currentState.Status != AppUpdateStatus.Downloading)
                {
                    return;
                }

                if (percent == lastPercent &&
                    update.IsIndeterminate == lastIndeterminate &&
                    update.State == lastState)
                {
                    return;
                }

                lastPercent = percent;
                lastIndeterminate = update.IsIndeterminate;
                lastState = update.State;

                PublishStateLocked(_currentState with
                {
                    DownloadProgress = clamped,
                    IsProgressIndeterminate = update.IsIndeterminate,
                    BytesDownloaded = update.BytesDownloaded,
                    TotalBytes = update.TotalBytes
                }, out snapshotToPublish);
            }

            if (snapshotToPublish is not null)
            {
                RaiseStateChanged(snapshotToPublish);
            }
        });

        StoreUpdateOperationState result;
        try
        {
            result = await _source.DownloadUpdatesAsync(batch, progress, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            AppUpdateSnapshot? canceledSnapshot = null;
            lock (_sync)
            {
                if (!_disposed && ReferenceEquals(_availableBatch, batch))
                {
                    PublishStateLocked(_currentState with
                    {
                        Status = AppUpdateStatus.UpdateAvailable,
                        DownloadProgress = 0,
                        IsProgressIndeterminate = false,
                        LastError = null,
                        CanRetryDownload = false,
                        CanRetryDeploy = false
                    }, out canceledSnapshot);
                }
            }

            if (canceledSnapshot is not null)
            {
                RaiseStateChanged(canceledSnapshot);
            }

            throw;
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "下载更新失败。");
            PublishDownloadFailure(batch, isMandatory, FormatExceptionMessage("下载更新", exception));
            return;
        }

        if (result != StoreUpdateOperationState.Completed)
        {
            var error = FormatOperationFailure("下载更新", result);
            _logger.LogWarning("下载更新未完成，状态：{State}", result);
            PublishDownloadFailure(batch, isMandatory, error);
            return;
        }

        var proceedToDeploy = false;
        AppUpdateSnapshot? readySnapshot = null;
        lock (_sync)
        {
            if (_disposed || !ReferenceEquals(_availableBatch, batch))
            {
                return;
            }

            _readyBatch = batch;
            _deploySubmittedForReadyBatch = false;
            if (deployImmediately)
            {
                proceedToDeploy = true;
            }
            else
            {
                PublishStateLocked(_currentState with
                {
                    Status = AppUpdateStatus.ReadyToInstall,
                    IsMandatory = isMandatory,
                    DownloadProgress = 1d,
                    IsProgressIndeterminate = false,
                    LastError = null,
                    CanRetryDownload = false,
                    CanRetryDeploy = false
                }, out readySnapshot);
            }
        }

        if (readySnapshot is not null)
        {
            RaiseStateChanged(readySnapshot);
        }

        if (proceedToDeploy)
        {
            await ExecuteDeployWithGateHeldAsync(batch, isMandatory, note: "强制更新部署")
                .ConfigureAwait(false);
        }
    }

    private async Task ExecuteDeployWithGateHeldAsync(
        IStoreUpdatePackageBatch batch,
        bool isMandatory,
        string note)
    {
        AppUpdateSnapshot? deployingSnapshot = null;
        lock (_sync)
        {
            if (_disposed || !ReferenceEquals(_readyBatch, batch) || _deploySubmittedForReadyBatch)
            {
                return;
            }

            _deploySubmittedForReadyBatch = true;
            PublishStateLocked(_currentState with
            {
                Status = AppUpdateStatus.Deploying,
                IsMandatory = isMandatory,
                DownloadProgress = 1d,
                IsProgressIndeterminate = true,
                LastError = null,
                CanRetryDownload = false,
                CanRetryDeploy = false
            }, out deployingSnapshot);
        }

        if (deployingSnapshot is not null)
        {
            RaiseStateChanged(deployingSnapshot);
        }

        FlushApplicationStateSafely(note);

        try
        {
            // Never cancel the underlying Store deployment once requested.
            var result = await _source.DeployUpdatesAsync(batch, progress: null, CancellationToken.None)
                .ConfigureAwait(false);

            if (result == StoreUpdateOperationState.Completed)
            {
                CompleteDeploySuccess(batch);
            }
            else
            {
                var error = FormatOperationFailure("部署更新", result);
                _logger.LogWarning("部署更新未完成，状态：{State}", result);
                PublishDeployFailure(batch, isMandatory, error);
            }
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "部署更新失败。");
            PublishDeployFailure(batch, isMandatory, FormatExceptionMessage("部署更新", exception));
        }
    }

    private async Task TrackClosingDeployAsync(
        IStoreUpdatePackageBatch batch,
        IProgress<StoreUpdateDownloadProgress> progress)
    {
        try
        {
            // Never cancel the underlying Store deployment on window close timeout.
            var result = await _source.DeployUpdatesAsync(batch, progress, CancellationToken.None)
                .ConfigureAwait(false);
            if (result == StoreUpdateOperationState.Completed)
            {
                CompleteDeploySuccess(batch);
            }
            else
            {
                _logger.LogWarning("关闭编辑器时部署更新未完成，状态：{State}", result);
                PublishDeployFailure(batch, _isMandatory, FormatOperationFailure("部署更新", result));
            }
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "关闭编辑器时请求部署更新失败。");
            PublishDeployFailure(batch, _isMandatory, FormatExceptionMessage("部署更新", exception));
        }
    }

    private void CompleteDeploySuccess(IStoreUpdatePackageBatch batch)
    {
        AppUpdateSnapshot? completedSnapshot = null;
        lock (_sync)
        {
            if (_disposed || !ReferenceEquals(_readyBatch, batch))
            {
                return;
            }

            _readyBatch = null;
            _availableBatch = null;
            _isMandatory = false;
            _deploySubmittedForReadyBatch = false;
            PublishStateLocked(_currentState with
            {
                Status = AppUpdateStatus.UpToDate,
                IsMandatory = false,
                DownloadProgress = 0,
                IsProgressIndeterminate = false,
                BytesDownloaded = 0,
                TotalBytes = 0,
                LastError = null,
                CanRetryDownload = false,
                CanRetryDeploy = false
            }, out completedSnapshot);
        }

        if (completedSnapshot is not null)
        {
            RaiseStateChanged(completedSnapshot);
        }
    }

    private void CompleteInFlightCheck(ref TaskCompletionSource? checkDone)
    {
        if (checkDone is null)
        {
            return;
        }

        TaskCompletionSource? completed = null;
        lock (_sync)
        {
            if (ReferenceEquals(_inFlightCheckDone, checkDone))
            {
                completed = _inFlightCheckDone;
                _inFlightCheckDone = null;
            }
        }

        checkDone = null;
        completed?.TrySetResult();
    }

    private void ResetCheckCanceled()
    {
        AppUpdateSnapshot? snapshot = null;
        lock (_sync)
        {
            _promoteInFlightCheckToManual = false;
            if (!_disposed && _currentState.Status == AppUpdateStatus.Checking)
            {
                PublishStateLocked(_currentState with
                {
                    Status = _readyBatch is not null
                        ? AppUpdateStatus.ReadyToInstall
                        : _availableBatch is not null
                            ? AppUpdateStatus.UpdateAvailable
                            : AppUpdateStatus.Idle,
                    LastError = null
                }, out snapshot);
            }
        }

        if (snapshot is not null)
        {
            RaiseStateChanged(snapshot);
        }
    }

    private void HandleCheckFailure(Exception exception)
    {
        bool effectiveManual;
        AppUpdateSnapshot? snapshot = null;
        AppUpdateNotification? notification = null;

        lock (_sync)
        {
            effectiveManual = _promoteInFlightCheckToManual;
            _promoteInFlightCheckToManual = false;
            if (_disposed)
            {
                return;
            }

            if (effectiveManual)
            {
                var friendly = FormatExceptionMessage("检查更新", exception);
                _logger.LogError(exception, "手动检查更新失败：{Message}", friendly);
                PublishStateLocked(_currentState with
                {
                    Status = AppUpdateStatus.Failed,
                    LastError = friendly,
                    CanRetryDownload = false,
                    CanRetryDeploy = false
                }, out snapshot);
                notification = new AppUpdateNotification(
                    AppUpdateNotificationKind.CheckFailed,
                    "检查更新失败",
                    friendly);
            }
            else
            {
                _logger.LogWarning(exception, "自动检查更新失败，已静默忽略。");
                PublishStateLocked(_currentState with
                {
                    Status = AppUpdateStatus.Idle,
                    LastError = null,
                    CanRetryDownload = false,
                    CanRetryDeploy = false
                }, out snapshot);
            }
        }

        if (snapshot is not null)
        {
            RaiseStateChanged(snapshot);
        }

        if (notification is not null)
        {
            RaiseNotification(notification);
        }
    }

    private void PublishDownloadFailure(IStoreUpdatePackageBatch batch, bool isMandatory, string error)
    {
        AppUpdateSnapshot? snapshot = null;
        lock (_sync)
        {
            if (_disposed || !ReferenceEquals(_availableBatch, batch))
            {
                return;
            }

            PublishStateLocked(_currentState with
            {
                Status = AppUpdateStatus.Failed,
                IsMandatory = isMandatory,
                IsProgressIndeterminate = false,
                LastError = error,
                CanRetryDownload = true,
                CanRetryDeploy = false
            }, out snapshot);
        }

        if (snapshot is not null)
        {
            RaiseStateChanged(snapshot);
        }
    }

    private void PublishDeployFailure(IStoreUpdatePackageBatch batch, bool isMandatory, string error)
    {
        AppUpdateSnapshot? snapshot = null;
        lock (_sync)
        {
            if (_disposed || !ReferenceEquals(_readyBatch, batch))
            {
                return;
            }

            _deploySubmittedForReadyBatch = false;
            PublishStateLocked(_currentState with
            {
                Status = AppUpdateStatus.Failed,
                IsMandatory = isMandatory,
                IsProgressIndeterminate = false,
                LastError = error,
                CanRetryDownload = false,
                CanRetryDeploy = true
            }, out snapshot);
        }

        if (snapshot is not null)
        {
            RaiseStateChanged(snapshot);
        }
    }

    private void FlushApplicationStateSafely(string note)
    {
        try
        {
            _sceneService?.FlushPending();
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "部署更新前保存场景失败。");
        }

        try
        {
            _settingsService.SaveSettings(note);
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "部署更新前保存应用设置失败。");
        }
    }

    private async Task ExecuteRefreshSystemCapabilityAsync(TaskCompletionSource<bool> refreshOwner)
    {
        var canAutoUpdate = false;
        try
        {
            canAutoUpdate = await QueryCanAutoUpdateSafelyAsync().ConfigureAwait(false);
            AppUpdateSnapshot? updated = null;
            lock (_sync)
            {
                if (ReferenceEquals(_inFlightCapabilityRefresh, refreshOwner))
                {
                    _inFlightCapabilityRefresh = null;
                }

                if (_disposed)
                {
                    canAutoUpdate = false;
                    return;
                }

                if (!_currentState.IsCapabilityKnown || _currentState.CanAutoUpdate != canAutoUpdate)
                {
                    _currentState = _currentState with
                    {
                        IsCapabilityKnown = true,
                        CanAutoUpdate = canAutoUpdate
                    };
                    updated = _currentState;
                }
            }

            if (updated is not null)
            {
                RaiseStateChanged(updated);
            }
        }
        finally
        {
            lock (_sync)
            {
                if (ReferenceEquals(_inFlightCapabilityRefresh, refreshOwner))
                {
                    _inFlightCapabilityRefresh = null;
                }
            }

            refreshOwner.TrySetResult(canAutoUpdate);
        }
    }

    private async Task<bool> QueryCanAutoUpdateSafelyAsync()
    {
        try
        {
            return await _source.CanSilentlyDownloadUpdatesAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "检测系统自动更新可用性失败。");
            return false;
        }
    }

    private void PublishStateLocked(AppUpdateSnapshot next, out AppUpdateSnapshot published)
    {
        _currentState = next;
        published = next;
    }

    private void RaiseStateChanged(AppUpdateSnapshot snapshot) => StateChanged?.Invoke(this, snapshot);

    private void RaiseNotification(AppUpdateNotification notification) => NotificationRaised?.Invoke(this, notification);

    private static string FormatOperationFailure(string actionName, StoreUpdateOperationState state) => state switch
    {
        StoreUpdateOperationState.Canceled => $"{actionName}已取消。",
        StoreUpdateOperationState.ErrorLowBattery => $"设备电量过低，无法{actionName}。请连接电源后重试。",
        StoreUpdateOperationState.ErrorWiFiRecommended => $"当前网络建议使用 WLAN 后再{actionName}。",
        StoreUpdateOperationState.ErrorWiFiRequired => $"当前网络设置要求连接 WLAN 后才能{actionName}。",
        _ => $"{actionName}未能完成，请稍后重试。"
    };

    private static string FormatExceptionMessage(string actionName, Exception exception)
    {
        if (HasHResult(exception, StoreLicenseMissingHResult))
        {
            return "当前安装环境未关联 Microsoft Store 许可，无法检查或安装商店更新。";
        }

        return string.IsNullOrWhiteSpace(exception.Message)
            ? $"{actionName}时发生未知错误，请稍后重试。"
            : exception.Message;
    }

    private static bool HasHResult(Exception exception, int targetHResult)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current.HResult == targetHResult)
            {
                return true;
            }
        }

        return false;
    }

    public void Dispose()
    {
        TaskCompletionSource<bool>? pendingCapabilityRefresh;
        TaskCompletionSource? pendingCheck;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            pendingCapabilityRefresh = _inFlightCapabilityRefresh;
            _inFlightCapabilityRefresh = null;
            pendingCheck = _inFlightCheckDone;
            _inFlightCheckDone = null;
        }

        pendingCapabilityRefresh?.TrySetResult(false);
        pendingCheck?.TrySetResult();
        _operationGate.Dispose();
    }

    private sealed class DirectProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
