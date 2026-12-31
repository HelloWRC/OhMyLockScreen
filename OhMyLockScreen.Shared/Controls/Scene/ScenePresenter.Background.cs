using System.ComponentModel;
using System.Diagnostics;
using Microsoft.UI.Xaml.Controls;
using OhMyLockScreen.Shared.Controls.UI;
using OhMyLockScreen.Shared.Models.Scene;
using OhMyLockScreen.Shared.Models.UI;
using OhMyLockScreen.VideoSurface;
using Windows.ApplicationModel;
using Windows.Storage;
using Windows.UI.Core;
using Windows.UI.Xaml;

namespace OhMyLockScreen.Shared.Controls.Scene;

public sealed partial class ScenePresenter
{
    public bool SkipVideoPlayback { get; internal set; }

    public VideoPlaybackClock BackgroundVideoClock => BackgroundVideo.Clock;

    public bool IsBackgroundVideoActive => _backgroundPath != null;

    public event EventHandler? BackgroundVideoStateChanged;

    private SceneSettings? _subscribedScene;
    private BackgroundSettings? _subscribedBackground;
    private Application? _backgroundApplication;
    private string? _backgroundPath;
    private Uri? _backgroundUri;
    private bool _backgroundSuspended;
    private bool _resumeBackground;
    private bool _backgroundEnded;
    private int _backgroundLifetime;
    private long _backgroundRequest;
    private bool _backgroundVideoOpened;
    private readonly HashSet<object> _softwareRenderingSources = [];
    private ToastMessage? _softwareRenderingToast;
    private TaskCompletionSource _backgroundReady = CreateCompletedBackgroundReady();

    private static TaskCompletionSource CreateCompletedBackgroundReady()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        completion.TrySetResult();
        return completion;
    }

    /// <summary>返回当前背景媒体（图片或视频首帧）准备就绪的任务；无背景或已就绪时立即完成。</summary>
    public Task WaitForBackgroundReadyAsync() => _backgroundReady.Task;

    private void BeginPendingBackgroundReady()
    {
        if (_backgroundReady.Task.IsCompleted)
        {
            _backgroundReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    private void CompleteBackgroundReady() => _backgroundReady.TrySetResult();

    private void AttachBackground()
    {
        _backgroundLifetime++;
        _backgroundApplication = Application.Current;
        if (_backgroundApplication != null)
        {
            _backgroundApplication.Suspending += OnBackgroundSuspending;
            _backgroundApplication.Resuming += OnBackgroundResuming;
        }

        BackgroundVideo.Opened += OnBackgroundOpened;
        BackgroundVideo.Failed += OnBackgroundFailed;
        BackgroundVideo.LoopBoundary += OnLoopBoundary;
        BackgroundVideo.Ended += OnBackgroundEnded;
        BackgroundVideo.SoftwareRenderingChanged += OnBackgroundSoftwareRenderingChanged;
        ReportSoftwareRendering(BackgroundVideo, BackgroundVideo.IsSoftwareRendering);
        UpdateBackgroundSubscriptions();
        UpdateBackground();
    }

    private void DetachBackground()
    {
        _backgroundLifetime++;
        _backgroundRequest++;
        if (_backgroundApplication != null)
        {
            _backgroundApplication.Suspending -= OnBackgroundSuspending;
            _backgroundApplication.Resuming -= OnBackgroundResuming;
            _backgroundApplication = null;
        }

        BackgroundVideo.Opened -= OnBackgroundOpened;
        BackgroundVideo.Failed -= OnBackgroundFailed;
        BackgroundVideo.LoopBoundary -= OnLoopBoundary;
        BackgroundVideo.Ended -= OnBackgroundEnded;
        BackgroundVideo.SoftwareRenderingChanged -= OnBackgroundSoftwareRenderingChanged;
        UpdateBackgroundSubscriptions();
        DetachSystemBackground();
        ReleaseBackground();
        ClearSoftwareRenderingWarning();
        CompleteBackgroundReady();
        StopVideoIdleMonitoring();
        _backgroundSuspended = false;
    }

    private void UpdateBackgroundSubscriptions()
    {
        if (_subscribedScene != null)
        {
            _subscribedScene.PropertyChanged -= OnBackgroundSettingsChanged;
        }

        if (_subscribedBackground != null)
        {
            _subscribedBackground.PropertyChanged -= OnBackgroundSettingsChanged;
        }

        _subscribedScene = IsActive ? Scene : null;
        _subscribedBackground = _subscribedScene?.Background;
        if (_subscribedScene != null)
        {
            _subscribedScene.PropertyChanged += OnBackgroundSettingsChanged;
        }

        if (_subscribedBackground != null)
        {
            _subscribedBackground.PropertyChanged += OnBackgroundSettingsChanged;
        }
    }

    private void OnBackgroundSettingsChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (ReferenceEquals(sender, _subscribedScene)
            && !string.IsNullOrEmpty(args.PropertyName)
            && args.PropertyName is not nameof(SceneSettings.Background) and not nameof(SceneSettings.SceneId))
        {
            return;
        }

        Action refresh = args.PropertyName switch
        {
            nameof(BackgroundSettings.ParallaxStrength) => RefreshParallaxStrength,
            nameof(BackgroundSettings.AttitudeParallaxStrength) => RefreshParallaxStrength,
            nameof(BackgroundSettings.Mode) when SuppressParallaxWithoutBackground => RefreshBackgroundMode,
            _ => RefreshBackgroundSettings
        };
        var dispatcher = TryGetBackgroundDispatcher();
        if (dispatcher == null || !TryGetThreadAccess(dispatcher, out var hasThreadAccess))
        {
            return;
        }

        if (hasThreadAccess)
        {
            refresh();
        }
        else
        {
            DispatchBackground(refresh);
        }
    }

    private void RefreshBackgroundMode()
    {
        RefreshParallaxStrength();
        UpdateBackground();
    }

    private void RefreshBackgroundSettings()
    {
        var previous = BlobUriConverter;
        UpdateBlobContext();
        if (!ReferenceEquals(previous, BlobUriConverter))
        {
            _featureAttacher?.Reload();
        }

        var backgroundChanged = !ReferenceEquals(_subscribedBackground, Scene?.Background);
        UpdateBackgroundSubscriptions();
        if (backgroundChanged)
        {
            RefreshParallaxStrength();
        }

        UpdateBackground();
    }

    private async void UpdateBackground()
    {
        if (!IsActive)
        {
            return;
        }

        var request = ++_backgroundRequest;
        UpdateSystemBackgroundSubscription();
        if (Scene?.Background is { Mode: BackgroundMode.Image } imageSettings)
        {
            UpdateWallpaperImage(imageSettings.ImageBlobId);
            return;
        }

        if (Scene is not { Background.Mode: BackgroundMode.Video } scene
            || string.IsNullOrWhiteSpace(scene.Background.BlobId)
            || SkipVideoPlayback)
        {
            ReleaseBackground();
            CompleteBackgroundReady();
            return;
        }

        try
        {
            var uri = BlobUriConverter?.Resolve(scene.Background.BlobId)
                ?? throw new FileNotFoundException("背景视频资产不存在。");

            if (_backgroundPath != null && uri == _backgroundUri)
            {
                UpdateVideoIdleMonitoring();
                BackgroundVideo.IsLooping = !PlayVideoOnce;
                TryRestartEndedVideo();
                UpdateBackgroundAudio();
                if (_backgroundVideoOpened)
                {
                    CompleteBackgroundReady();
                }
                return;
            }

            BeginPendingBackgroundReady();
            ReleaseBackground();
            var file = await StorageFile.GetFileFromApplicationUriAsync(uri);
            await ApplyBackgroundRequestAsync(request, () => ShowBackgroundVideo(uri, file.Path));
        }
        catch (Exception exception)
        {
            await ApplyBackgroundRequestAsync(request, () => FailBackground($"无法加载背景视频：{exception.Message}"));
        }
    }

    private Task ApplyBackgroundRequestAsync(long request, Action apply) =>
        ApplyBackgroundUpdateAsync(() =>
        {
            if (request == _backgroundRequest)
            {
                apply();
            }
        });

    private async Task ApplyBackgroundUpdateAsync(Action apply)
    {
        void ApplyIfCurrent()
        {
            if (IsActive)
            {
                apply();
            }
        }

        var dispatcher = TryGetBackgroundDispatcher();
        if (dispatcher == null || !TryGetThreadAccess(dispatcher, out var hasThreadAccess))
        {
            return;
        }

        if (hasThreadAccess)
        {
            ApplyIfCurrent();
        }
        else
        {
            try
            {
                await dispatcher.RunAsync(CoreDispatcherPriority.Normal, ApplyIfCurrent);
            }
            catch (Exception exception)
            {
                Debug.WriteLine($"无法调度背景更新：{exception}");
            }
        }
    }

    private void ShowBackgroundVideo(Uri uri, string path)
    {
        _backgroundUri = uri;
        _backgroundPath = path;
        _backgroundVideoOpened = false;
        UpdateVideoIdleMonitoring();
        BackgroundVideo.IsLooping = !PlayVideoOnce;
        BackgroundLayer.Visibility = Visibility.Visible;
        BackgroundVideo.Source = path;
        if (_backgroundPath == null)
        {
            return;
        }

        UpdateBackgroundAudio();
        if (_backgroundSuspended)
        {
            _resumeBackground = true;
        }
        else
        {
            BackgroundVideo.Play();
        }
        BackgroundVideoStateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnBackgroundOpened(object? sender, EventArgs args)
    {
        _backgroundVideoOpened = true;
        CompleteBackgroundReady();
    }

    private void OnBackgroundFailed(object? sender, Exception error) =>
        FailBackground($"无法播放背景视频：{error.GetBaseException().Message}");

    private void OnLoopBoundary(object? sender, VideoLoopEventArgs args) =>
        args.Cancel = PlayVideoOnce || IsVideoIdle || IsDismissing || _backgroundSuspended;

    private void OnBackgroundEnded(object? sender, EventArgs args)
    {
        _backgroundEnded = true;
        _resumeBackground = false;
        UpdateBackgroundAudio();
    }

    private void OnBackgroundSoftwareRenderingChanged(object? sender, EventArgs args) =>
        ReportSoftwareRendering(BackgroundVideo, BackgroundVideo.IsSoftwareRendering);

    public void ReportSoftwareRendering(object source, bool isSoftwareRendering)
    {
        ArgumentNullException.ThrowIfNull(source);

        var dispatcher = TryGetBackgroundDispatcher();
        if (dispatcher == null || !TryGetThreadAccess(dispatcher, out var hasThreadAccess))
        {
            return;
        }

        if (hasThreadAccess)
        {
            ApplySoftwareRenderingState(source, isSoftwareRendering);
        }
        else
        {
            DispatchBackground(() => ApplySoftwareRenderingState(source, isSoftwareRendering));
        }
    }

    private void ApplySoftwareRenderingState(object source, bool isSoftwareRendering)
    {
        if (!IsActive)
        {
            return;
        }

        if (isSoftwareRendering)
        {
            var wasEmpty = _softwareRenderingSources.Count == 0;
            _softwareRenderingSources.Add(source);
            if (wasEmpty)
            {
                ShowSoftwareRenderingWarning();
            }
        }
        else if (_softwareRenderingSources.Remove(source) && _softwareRenderingSources.Count == 0)
        {
            CloseSoftwareRenderingWarning();
        }
    }

    private void ShowSoftwareRenderingWarning()
    {
        CloseSoftwareRenderingWarning();
        var toast = new ToastMessage(
            "视频硬件加速不可用",
            "当前视频已回退到软件解码或软件渲染，可能会导致较高的 CPU 占用或播放卡顿。")
        {
            Severity = InfoBarSeverity.Warning,
            AutoClose = false
        };
        if (WindowToastHost.TryFind(this)?.TryShow(toast) == true)
        {
            _softwareRenderingToast = toast;
        }
    }

    private void CloseSoftwareRenderingWarning()
    {
        _softwareRenderingToast?.Close();
        _softwareRenderingToast = null;
    }

    private void ClearSoftwareRenderingWarning()
    {
        _softwareRenderingSources.Clear();
        CloseSoftwareRenderingWarning();
    }

    internal bool? DesktopVisible { get; private set; }
    internal event EventHandler? DesktopVisibilityChanged;

    internal void SetDesktopVisibility(bool visible)
    {
        if (DesktopVisible == visible) return;
        DesktopVisible = visible;
        _drivers?.SetVisible(CanUpdateDrivers);
        UpdateBackgroundAudio();
        SyncAccelerometerParallax();
        DesktopVisibilityChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateBackgroundAudio() =>
        BackgroundVideo.IsMuted = _backgroundEnded || _backgroundSuspended || IsDismissing ||
            Scene?.Background.EnableSound != true || (DesktopVisible ?? _viewWindow?.Visible) != true;

    private void TryRestartEndedVideo()
    {
        if (!_backgroundEnded || _backgroundSuspended || IsDismissing || PlayVideoOnce || IsVideoIdle)
        {
            return;
        }

        _backgroundEnded = false;
        BackgroundVideo.Play();
        UpdateBackgroundAudio();
    }

    private async void OnBackgroundSuspending(object sender, SuspendingEventArgs args)
    {
        if (!IsActive)
        {
            return;
        }

        var lifetime = _backgroundLifetime;
        var dispatcher = TryGetBackgroundDispatcher();
        if (dispatcher == null || !TryGetThreadAccess(dispatcher, out var hasThreadAccess))
        {
            return;
        }

        if (hasThreadAccess)
        {
            TryPauseBackground(lifetime);
            return;
        }

        SuspendingDeferral? deferral = null;
        try
        {
            deferral = args?.SuspendingOperation?.GetDeferral();
            await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => TryPauseBackground(lifetime));
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"无法暂停背景播放：{exception}");
        }
        finally
        {
            try
            {
                deferral?.Complete();
            }
            catch (Exception exception)
            {
                Debug.WriteLine($"无法完成背景挂起延迟：{exception}");
            }
        }
    }

    private CoreDispatcher? TryGetBackgroundDispatcher()
    {
        try
        {
            return Dispatcher;
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"无法获取背景调度器：{exception}");
            return null;
        }
    }

    private static bool TryGetThreadAccess(CoreDispatcher dispatcher, out bool hasThreadAccess)
    {
        try
        {
            hasThreadAccess = dispatcher.HasThreadAccess;
            return true;
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"无法检查背景调度器线程访问权限：{exception}");
            hasThreadAccess = false;
            return false;
        }
    }

    private void TryPauseBackground(int lifetime)
    {
        if (!IsActive || lifetime != _backgroundLifetime)
        {
            return;
        }

        try
        {
            PauseBackground();
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"无法暂停背景播放：{exception}");
        }
    }

    private void PauseBackground()
    {
        if (_backgroundSuspended)
        {
            return;
        }

        _backgroundSuspended = true;
        _drivers?.SetVisible(false);
        SyncAccelerometerParallax();
        ResetParallaxMotion();
        _resumeBackground = _backgroundPath != null && !_backgroundEnded;
        if (_resumeBackground)
        {
            BackgroundVideo.Pause();
        }

        UpdateBackgroundAudio();
        BackgroundVideo.Trim();
    }

    private void OnBackgroundResuming(object? sender, object args)
    {
        DispatchBackground(() =>
        {
            _backgroundSuspended = false;
            _drivers?.SetVisible(CanUpdateDrivers);
            SyncAccelerometerParallax();
            UpdateParallaxTarget();
            if (_backgroundEnded)
            {
                TryRestartEndedVideo();
            }
            else if (_resumeBackground)
            {
                BackgroundVideo.Play();
            }

            _resumeBackground = false;
            UpdateBackgroundAudio();
        });
    }

    private async void DispatchBackground(Action action)
    {
        var dispatcher = TryGetBackgroundDispatcher();
        if (dispatcher == null)
        {
            return;
        }

        var lifetime = _backgroundLifetime;
        try
        {
            await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                if (IsActive && lifetime == _backgroundLifetime)
                {
                    action();
                }
            });
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"无法调度背景播放更新：{exception}");
        }
    }

    private void FailBackground(string message)
    {
        ReleaseBackground();
        CompleteBackgroundReady();
        BackgroundFailed?.Invoke(this, message);
    }

    private void ReleaseBackground()
    {
        var wasActive = _backgroundPath != null;
        _backgroundPath = null;
        _backgroundUri = null;
        _backgroundVideoOpened = false;
        _resumeBackground = false;
        _backgroundEnded = false;
        UpdateVideoIdleMonitoring();
        BackgroundVideo.Close();
        ClearWallpaperImage();
        BackgroundLayer.Visibility = Visibility.Collapsed;
        if (wasActive)
        {
            BackgroundVideoStateChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
