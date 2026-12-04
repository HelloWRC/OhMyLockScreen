using System.ComponentModel;
using Microsoft.UI.Xaml.Controls;
using OhMyLockScreen.Abstractions.Services.Update;
using OhMyLockScreen.Controls.Update;
using OhMyLockScreen.Models.Update;
using OhMyLockScreen.Shared.Controls.UI;
using OhMyLockScreen.Shared.Helpers.UI;
using OhMyLockScreen.Shared.Models.UI;
using OhMyLockScreen.Views;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace OhMyLockScreen.Services.Update;

/// <summary>在桌面窗口右上角呈现应用更新生命周期的窗口内 Toast。</summary>
public sealed class AppUpdateToastPresenter : IDisposable
{
    internal const string DownloadActionTemplateKey = "UpdateDownloadActionButtonTemplate";
    internal const string InstallActionTemplateKey = "UpdateInstallActionButtonTemplate";
    internal const string RetryActionTemplateKey = "UpdateRetryActionButtonTemplate";

    private readonly Window _window;
    private readonly Frame _rootFrame;
    private readonly IAppUpdateService _service;
    private readonly CoreDispatcher _dispatcher;

    private ToastMessage? _activeToast;
    private AppUpdateStatus? _activeToastStatus;
    private UpdateDownloadProgressContent? _activeProgressContent;
    private ToastMessage? _transientToast;
    private AppUpdateStatus? _userDismissedStatus;
    private bool _closingProgrammatically;
    private bool _disposed;

    public AppUpdateToastPresenter(Window window, Frame rootFrame, IAppUpdateService service)
    {
        _window = window ?? throw new ArgumentNullException(nameof(window));
        _rootFrame = rootFrame ?? throw new ArgumentNullException(nameof(rootFrame));
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _dispatcher = window.Dispatcher;

        _service.StateChanged += OnStateChanged;
        _service.NotificationRaised += OnNotificationRaised;
        _rootFrame.Navigated += OnFrameNavigated;

        Dispatch(() => ApplyState(_service.CurrentState));
    }

    private bool IsInPreviewPage => _rootFrame.Content is ScenePreviewPage;

    private void OnStateChanged(object? sender, AppUpdateSnapshot snapshot) =>
        Dispatch(() => ApplyState(snapshot));

    private void OnNotificationRaised(object? sender, AppUpdateNotification notification) =>
        Dispatch(() => ShowNotification(notification));

    private void OnFrameNavigated(object sender, NavigationEventArgs args) =>
        Dispatch(() => ApplyState(_service.CurrentState));

    private void Dispatch(Action action)
    {
        if (_disposed)
        {
            return;
        }

        if (_dispatcher.HasThreadAccess)
        {
            action();
            return;
        }

        _ = _dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
        {
            if (!_disposed)
            {
                action();
            }
        });
    }

    private void ApplyState(AppUpdateSnapshot snapshot)
    {
        if (_disposed || _window.Content is not WindowToastHost)
        {
            return;
        }

        if (IsInPreviewPage)
        {
            CloseActiveToast(programmatic: true);
            CloseTransientToast();
            return;
        }

        switch (snapshot.Status)
        {
            case AppUpdateStatus.Idle:
            case AppUpdateStatus.UpToDate:
                _userDismissedStatus = null;
                CloseActiveToast(programmatic: true);
                break;

            case AppUpdateStatus.Checking:
                _userDismissedStatus = null;
                CloseActiveToast(programmatic: true);
                CloseTransientToast();
                break;

            case AppUpdateStatus.UpdateAvailable:
                if (_userDismissedStatus == AppUpdateStatus.UpdateAvailable)
                {
                    return;
                }

                if (_activeToast is { IsOpen: true } && _activeToastStatus == AppUpdateStatus.UpdateAvailable)
                {
                    return;
                }

                CloseActiveToast(programmatic: true);
                var downloadButton = TryCreateActionButton(
                    DownloadActionTemplateKey,
                    () => _ = _service.DownloadAvailableUpdatesAsync());
                var availableToast = new ToastMessage("发现新版本", "检测到可用的应用更新。")
                {
                    Severity = InfoBarSeverity.Informational,
                    AutoClose = false,
                    CanUserClose = true,
                    ActionContent = downloadButton
                };
                ShowStatusToast(availableToast, AppUpdateStatus.UpdateAvailable, progressContent: null);
                break;

            case AppUpdateStatus.Downloading:
                if (_userDismissedStatus == AppUpdateStatus.Downloading)
                {
                    return;
                }

                var downloadingTitle = snapshot.IsMandatory ? "正在下载强制更新" : "正在下载更新";
                var percent = ToPercent(snapshot.DownloadProgress);
                var downloadingMessage = snapshot.IsProgressIndeterminate
                    ? "正在准备下载更新…"
                    : $"已下载 {percent}%";

                if (_activeToast is { IsOpen: true } &&
                    _activeToastStatus == AppUpdateStatus.Downloading &&
                    _activeProgressContent is not null)
                {
                    _activeToast.Title = downloadingTitle;
                    _activeToast.Message = downloadingMessage;
                    _activeProgressContent.IsIndeterminate = snapshot.IsProgressIndeterminate;
                    _activeProgressContent.ProgressPercentage = percent;
                    return;
                }

                CloseActiveToast(programmatic: true);
                var progressContent = new UpdateDownloadProgressContent
                {
                    IsIndeterminate = snapshot.IsProgressIndeterminate,
                    ProgressPercentage = percent
                };
                var downloadingToast = new ToastMessage(downloadingTitle, downloadingMessage)
                {
                    Severity = InfoBarSeverity.Informational,
                    AutoClose = false,
                    CanUserClose = true,
                    Content = progressContent
                };
                ShowStatusToast(downloadingToast, AppUpdateStatus.Downloading, progressContent);
                break;

            case AppUpdateStatus.ReadyToInstall:
                if (_userDismissedStatus == AppUpdateStatus.ReadyToInstall)
                {
                    return;
                }

                if (_activeToast is { IsOpen: true } && _activeToastStatus == AppUpdateStatus.ReadyToInstall)
                {
                    return;
                }

                CloseActiveToast(programmatic: true);
                var installButton = TryCreateActionButton(
                    InstallActionTemplateKey,
                    () => _ = _service.DeployDownloadedUpdatesAsync());
                var readyToast = new ToastMessage(
                    "更新已准备就绪",
                    "新版本已下载完成，可点击立即重启并安装，或在关闭编辑器后自动部署。")
                {
                    Severity = InfoBarSeverity.Success,
                    AutoClose = false,
                    CanUserClose = true,
                    ActionContent = installButton
                };
                ShowStatusToast(readyToast, AppUpdateStatus.ReadyToInstall, progressContent: null);
                break;

            case AppUpdateStatus.Deploying:
                if (_userDismissedStatus == AppUpdateStatus.Deploying)
                {
                    return;
                }

                var deployingTitle = snapshot.IsMandatory ? "正在部署强制更新" : "正在部署更新";
                const string deployingMessage = "正在请求系统部署更新，应用将自动关闭…";

                if (_activeToast is { IsOpen: true } &&
                    _activeToastStatus is AppUpdateStatus.Downloading or AppUpdateStatus.Deploying &&
                    _activeProgressContent is not null)
                {
                    _userDismissedStatus = null;
                    _activeToastStatus = AppUpdateStatus.Deploying;
                    _activeToast.Title = deployingTitle;
                    _activeToast.Message = deployingMessage;
                    _activeProgressContent.IsIndeterminate = true;
                    return;
                }

                CloseActiveToast(programmatic: true);
                var deployingProgress = new UpdateDownloadProgressContent
                {
                    IsIndeterminate = true,
                    ProgressPercentage = 100
                };
                var deployingToast = new ToastMessage(deployingTitle, deployingMessage)
                {
                    Severity = InfoBarSeverity.Informational,
                    AutoClose = false,
                    CanUserClose = true,
                    Content = deployingProgress
                };
                ShowStatusToast(deployingToast, AppUpdateStatus.Deploying, deployingProgress);
                break;

            case AppUpdateStatus.Failed:
                if (!snapshot.CanRetryDownload && !snapshot.CanRetryDeploy)
                {
                    _userDismissedStatus = null;
                    CloseActiveToast(programmatic: true);
                    return;
                }

                if (_userDismissedStatus == AppUpdateStatus.Failed)
                {
                    return;
                }

                var failureMessage = string.IsNullOrWhiteSpace(snapshot.LastError) ? "请稍后重试。" : snapshot.LastError;
                if (_activeToast is { IsOpen: true } &&
                    _activeToastStatus == AppUpdateStatus.Failed &&
                    string.Equals(_activeToast.Message, failureMessage, StringComparison.Ordinal))
                {
                    return;
                }

                CloseActiveToast(programmatic: true);
                var retryButton = TryCreateActionButton(
                    RetryActionTemplateKey,
                    () =>
                    {
                        if (snapshot.CanRetryDeploy)
                        {
                            _ = _service.DeployDownloadedUpdatesAsync();
                        }
                        else if (snapshot.CanRetryDownload)
                        {
                            _ = _service.DownloadAvailableUpdatesAsync();
                        }
                    });
                var failureTitle = snapshot.CanRetryDeploy ? "部署更新失败" : "下载更新失败";
                var failedToast = new ToastMessage(failureTitle, failureMessage)
                {
                    Severity = InfoBarSeverity.Error,
                    AutoClose = false,
                    CanUserClose = true,
                    ActionContent = retryButton
                };
                ShowStatusToast(failedToast, AppUpdateStatus.Failed, progressContent: null);
                break;
        }
    }

    private void ShowNotification(AppUpdateNotification notification)
    {
        if (_disposed || IsInPreviewPage || _window.Content is not WindowToastHost)
        {
            return;
        }

        CloseTransientToast();
        _transientToast = notification.Kind == AppUpdateNotificationKind.UpToDate
            ? _window.ShowSuccessToastRef(notification.Message)
            : _window.ShowToastRef(new ToastMessage(notification.Title, notification.Message)
            {
                Severity = InfoBarSeverity.Error,
                AutoClose = false,
                CanUserClose = true
            });
    }

    private void ShowStatusToast(
        ToastMessage toast,
        AppUpdateStatus status,
        UpdateDownloadProgressContent? progressContent)
    {
        _userDismissedStatus = null;
        _activeToast = toast;
        _activeToastStatus = status;
        _activeProgressContent = progressContent;
        toast.PropertyChanged += OnActiveToastPropertyChanged;
        _window.ShowToastRef(toast);
    }

    private void OnActiveToastPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (_activeToast is not { } active ||
            !ReferenceEquals(sender, active) ||
            (args.PropertyName != nameof(ToastMessage.IsOpen) && !string.IsNullOrEmpty(args.PropertyName)) ||
            active.IsOpen)
        {
            return;
        }

        var closedStatus = _activeToastStatus;
        var shouldMarkDismissed = !_closingProgrammatically &&
                                  !_disposed &&
                                  !IsInPreviewPage &&
                                  _window.Content is WindowToastHost;
        DetachActiveToast();
        if (shouldMarkDismissed)
        {
            _userDismissedStatus = closedStatus;
        }
    }

    private void CloseActiveToast(bool programmatic)
    {
        if (_activeToast is not { } toast)
        {
            return;
        }

        _closingProgrammatically = programmatic;
        try
        {
            DetachActiveToast();
            toast.Close();
        }
        finally
        {
            _closingProgrammatically = false;
        }
    }

    private void DetachActiveToast()
    {
        if (_activeToast is not null)
        {
            _activeToast.PropertyChanged -= OnActiveToastPropertyChanged;
        }

        _activeToast = null;
        _activeToastStatus = null;
        _activeProgressContent = null;
    }

    private void CloseTransientToast()
    {
        var toast = _transientToast;
        _transientToast = null;
        toast?.Close();
    }

    private Button? TryCreateActionButton(string templateKey, Action onClick)
    {
        if (Application.Current?.Resources.TryGetValue(templateKey, out var value) != true ||
            value is not DataTemplate template ||
            template.LoadContent() is not Button button)
        {
            return null;
        }

        button.Click += (_, _) =>
        {
            if (_disposed || !button.IsEnabled)
            {
                return;
            }

            button.IsEnabled = false;
            onClick();
        };
        return button;
    }

    internal IDisposable BeginProgrammaticHostClear()
    {
        _closingProgrammatically = true;
        return new HostClearScope(this);
    }

    private static int ToPercent(double progress) =>
        (int)Math.Clamp(Math.Round((double.IsFinite(progress) ? progress : 0d) * 100d, MidpointRounding.AwayFromZero), 0, 100);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _service.StateChanged -= OnStateChanged;
        _service.NotificationRaised -= OnNotificationRaised;
        _rootFrame.Navigated -= OnFrameNavigated;
        CloseActiveToast(programmatic: true);
        CloseTransientToast();
    }

    private sealed class HostClearScope(AppUpdateToastPresenter owner) : IDisposable
    {
        private AppUpdateToastPresenter? _owner = owner;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _owner, null) is { } target)
            {
                target._closingProgrammatically = false;
            }
        }
    }
}
