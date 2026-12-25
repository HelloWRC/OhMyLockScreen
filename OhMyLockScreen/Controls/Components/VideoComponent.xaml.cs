using System.ComponentModel;
using System.Diagnostics;
using OhMyLockScreen.Models.Scene;
using OhMyLockScreen.Shared.Controls.Scene;
using OhMyLockScreen.Shared.Abstractions.Controls.Scene;
using OhMyLockScreen.Shared.Attributes.Scene;
using OhMyLockScreen.VideoSurface;
using Windows.ApplicationModel;
using Windows.Storage;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media;

namespace OhMyLockScreen.Controls.Components;

[ComponentInfo(Id, "视频", FluentIcons.Common.Icon.Video, "播放本地视频文件。")]
[ComponentDefaultFeatures(typeof(VideoComponentDefaults))]
public sealed partial class VideoComponent : VideoComponentBase, IComponentLoadState
{
    public const string Id = "omls.components.video";

    private VideoComponentSettings? _observedSettings;
    private ISceneVideoHost? _videoHost;
    private Application? _application;
    private Window? _window;
    private string? _videoPath;
    private Uri? _videoUri;
    private TaskCompletionSource<bool>? _loadCompletion;
    private long _visibilityCallbackToken;
    private long _loadRequest;
    private int _lifetime;
    private bool _loaded;
    private bool _suspended;
    private bool _resumeAfterSuspend;
    private bool _ended;
    private bool _failed;
    private bool _usingBackgroundClock;

    public VideoComponent()
    {
        InitializeComponent();
        IsHitTestVisible = false;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    Task<bool> IComponentLoadState.LoadCompletion => _loadCompletion?.Task ?? Task.FromResult(false);

    TimeSpan IComponentLoadState.ScreenshotDelay => TimeSpan.Zero;

    private bool UseBackgroundClock =>
        SettingsInternal is VideoComponentSettings { SyncWithBackgroundClock: true }
        && _videoHost?.IsBackgroundVideoActive == true;

    private bool IsDismissing => _videoHost?.IsDismissing == true;

    private bool IsHostIdle => _videoHost?.IsVideoIdle == true;

    private bool IsPlayOnce => SettingsInternal is VideoComponentSettings { PlayOnce: true };

    private bool IsEffectivelyVisible => Visibility == Visibility.Visible && !IsHiddenAtRuntime;

    protected override void OnBlobUriConverterChanged()
    {
        base.OnBlobUriConverterChanged();
        if (_loaded)
        {
            UpdateVideo();
        }
    }

    protected override void OnIsEditingChanged()
    {
        base.OnIsEditingChanged();
        if (_loaded)
        {
            UpdatePlaceholder();
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        _lifetime++;
        _window = Window.Current;
        if (_window != null)
        {
            _window.VisibilityChanged += OnWindowVisibilityChanged;
            _window.Closed += OnWindowClosed;
        }

        _application = Application.Current;
        if (_application != null)
        {
            _application.Suspending += OnApplicationSuspending;
            _application.Resuming += OnApplicationResuming;
        }

        _videoHost = FindAncestorVideoHost(this);
        if (_videoHost != null)
        {
            _videoHost.BackgroundVideoStateChanged += OnBackgroundVideoStateChanged;
            _videoHost.VideoIdleChanged += OnVideoIdleChanged;
            _videoHost.DismissalStarted += OnDismissalStarted;
            if (_videoHost is ScenePresenter presenter) presenter.DesktopVisibilityChanged += OnDesktopVisibilityChanged;
        }

        _visibilityCallbackToken = RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => UpdateAudio());

        Player.Failed += OnPlayerFailed;
        Player.LoopBoundary += OnPlayerLoopBoundary;
        Player.Ended += OnPlayerEnded;
        Player.SoftwareRenderingChanged += OnPlayerSoftwareRenderingChanged;
        _videoHost?.ReportSoftwareRendering(this, Player.IsSoftwareRendering);

        ObserveSettings(SettingsInternal as VideoComponentSettings);
        UpdateVideo();
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        if (IsLoaded || !_loaded)
        {
            return;
        }

        Deactivate();
    }

    private void Deactivate()
    {
        _loaded = false;
        _lifetime++;
        _loadRequest++;
        ObserveSettings(null);

        if (_visibilityCallbackToken != 0)
        {
            UnregisterPropertyChangedCallback(VisibilityProperty, _visibilityCallbackToken);
            _visibilityCallbackToken = 0;
        }

        if (_window != null)
        {
            _window.VisibilityChanged -= OnWindowVisibilityChanged;
            _window.Closed -= OnWindowClosed;
            _window = null;
        }

        if (_application != null)
        {
            _application.Suspending -= OnApplicationSuspending;
            _application.Resuming -= OnApplicationResuming;
            _application = null;
        }

        if (_videoHost != null)
        {
            _videoHost.ReportSoftwareRendering(this, false);
            _videoHost.BackgroundVideoStateChanged -= OnBackgroundVideoStateChanged;
            _videoHost.VideoIdleChanged -= OnVideoIdleChanged;
            _videoHost.DismissalStarted -= OnDismissalStarted;
            if (_videoHost is ScenePresenter presenter) presenter.DesktopVisibilityChanged -= OnDesktopVisibilityChanged;
            _videoHost = null;
        }

        Player.Failed -= OnPlayerFailed;
        Player.LoopBoundary -= OnPlayerLoopBoundary;
        Player.Ended -= OnPlayerEnded;
        Player.SoftwareRenderingChanged -= OnPlayerSoftwareRenderingChanged;

        ReleaseVideo();
        _suspended = false;
        CompleteLoad(false);
    }

    private void ObserveSettings(VideoComponentSettings? settings)
    {
        if (_observedSettings != null)
        {
            _observedSettings.PropertyChanged -= OnSettingsPropertyChanged;
        }

        _observedSettings = settings;
        if (_observedSettings != null)
        {
            _observedSettings.PropertyChanged += OnSettingsPropertyChanged;
        }
    }

    private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (!_loaded || !ReferenceEquals(sender, _observedSettings))
        {
            return;
        }

        void Apply()
        {
            if (!_loaded || !ReferenceEquals(sender, _observedSettings))
            {
                return;
            }

            switch (args.PropertyName)
            {
                case nameof(VideoComponentSettings.Stretch):
                    ApplyStretch();
                    break;
                case nameof(VideoComponentSettings.EnableSound):
                    UpdateAudio();
                    break;
                case nameof(VideoComponentSettings.PlayOnce):
                    ApplyPlayOnce();
                    break;
                case nameof(VideoComponentSettings.SyncWithBackgroundClock):
                    ApplyClockMode();
                    break;
                case nameof(VideoComponentSettings.FileName):
                    break;
                default:
                    UpdateVideo();
                    break;
            }
        }

        var dispatcher = TryGetDispatcher();
        if (dispatcher == null || !TryGetThreadAccess(dispatcher, out var hasAccess))
        {
            return;
        }

        if (hasAccess)
        {
            Apply();
        }
        else
        {
            DispatchToUi(Apply);
        }
    }

    private async void UpdateVideo()
    {
        if (!_loaded)
        {
            return;
        }

        var request = ++_loadRequest;
        if (SettingsInternal is not VideoComponentSettings settings
            || string.IsNullOrWhiteSpace(settings.BlobId))
        {
            _failed = false;
            ReleaseVideo();
            UpdatePlaceholder();
            CompleteLoad(false);
            return;
        }

        try
        {
            var uri = BlobUriConverter?.Resolve(settings.BlobId)
                ?? throw new FileNotFoundException("视频资产不存在。");

            if (_videoPath != null && uri == _videoUri && _videoHost?.SkipVideoPlayback != true)
            {
                ApplyStretch();
                ApplyPlayOnce();
                ApplyClockMode();
                UpdateAudio();
                UpdatePlaceholder();
                return;
            }

            ReleaseVideo();
            _loadCompletion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var file = await StorageFile.GetFileFromApplicationUriAsync(uri);
            await ApplyRequestAsync(request, () => ShowVideo(uri, file.Path));
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"无法加载视频组件资产：{exception.Message}");
            await ApplyRequestAsync(request, () => FailVideo());
        }
    }

    private void ShowVideo(Uri uri, string path)
    {
        if (SettingsInternal is not VideoComponentSettings settings)
        {
            CompleteLoad(false);
            return;
        }

        _videoUri = uri;
        _videoPath = path;
        _failed = false;
        _ended = false;

        ApplyStretch();

        if (_videoHost?.SkipVideoPlayback == true)
        {
            Player.Visibility = Visibility.Collapsed;
            UpdatePlaceholder();
            var handled = false;
            StartStaticFrameCapture(path, _loadRequest, ref handled);
            if (!handled)
            {
                CompleteLoad(false);
            }

            return;
        }

        ClearStaticFrame();
        Player.IsLooping = !settings.PlayOnce;
        BindClockBeforeOpen();
        Player.Visibility = Visibility.Visible;
        UpdatePlaceholder();
        Player.Source = path;
        if (_videoPath == null)
        {
            CompleteLoad(false);
            return;
        }

        UpdateAudio();
        if (!_usingBackgroundClock)
        {
            if (_suspended)
            {
                _resumeAfterSuspend = true;
            }
            else
            {
                Player.Play();
            }
        }

        CompleteLoad(true);
    }

    private void BindClockBeforeOpen()
    {
        if (UseBackgroundClock)
        {
            _usingBackgroundClock = true;
            Player.Clock = _videoHost!.BackgroundVideoClock;
        }
        else
        {
            _usingBackgroundClock = false;
            Player.UsePrivateClock();
        }
    }

    private void ApplyStretch()
    {
        if (SettingsInternal is not VideoComponentSettings settings)
        {
            return;
        }

        Player.Stretch = settings.Stretch;
        StaticFrameImage.Stretch = settings.Stretch;
    }

    private void ApplyPlayOnce()
    {
        if (SettingsInternal is not VideoComponentSettings settings)
        {
            return;
        }

        Player.IsLooping = !settings.PlayOnce;
        if (_videoPath == null || _videoHost?.SkipVideoPlayback == true)
        {
            return;
        }

        if (_ended && !settings.PlayOnce)
        {
            TryRestartEndedVideo();
        }

        UpdateAudio();
    }

    private void ApplyClockMode()
    {
        if (_videoPath == null || _videoHost?.SkipVideoPlayback == true)
        {
            _usingBackgroundClock = UseBackgroundClock;
            return;
        }

        var shouldSync = UseBackgroundClock;
        if (shouldSync == _usingBackgroundClock)
        {
            return;
        }

        _usingBackgroundClock = shouldSync;
        if (shouldSync)
        {
            _resumeAfterSuspend = false;
            Player.Clock = _videoHost!.BackgroundVideoClock;
            if (_ended && !IsPlayOnce)
            {
                _ended = false;
                Player.Resync();
            }
        }
        else
        {
            Player.UsePrivateClock();
            if (_ended && !IsPlayOnce && !IsHostIdle && !IsDismissing && !_suspended)
            {
                _ended = false;
            }

            if (_suspended)
            {
                _resumeAfterSuspend = !_ended;
            }
            else if (!_ended && !IsDismissing)
            {
                Player.Play();
            }
        }

        UpdateAudio();
    }

    private void TryRestartEndedVideo()
    {
        if (!_ended || _videoPath == null || IsPlayOnce || IsDismissing || _suspended)
        {
            return;
        }

        if (_usingBackgroundClock)
        {
            _ended = false;
            Player.Resync();
            UpdateAudio();
            return;
        }

        if (IsHostIdle)
        {
            return;
        }

        _ended = false;
        Player.Play();
        UpdateAudio();
    }

    private void OnBackgroundVideoStateChanged(object? sender, EventArgs args)
    {
        if (!_loaded)
        {
            return;
        }

        DispatchOrRun(ApplyClockMode);
    }

    private void OnVideoIdleChanged(object? sender, EventArgs args)
    {
        if (!_loaded)
        {
            return;
        }

        DispatchOrRun(() =>
        {
            if (!_usingBackgroundClock && _ended)
            {
                TryRestartEndedVideo();
            }
        });
    }

    private void OnDismissalStarted(object? sender, EventArgs args)
    {
        if (!_loaded)
        {
            return;
        }

        DispatchOrRun(UpdateAudio);
    }

    private void OnWindowVisibilityChanged(object sender, VisibilityChangedEventArgs args) => UpdateAudio();

    private void OnWindowClosed(object sender, CoreWindowEventArgs args)
    {
        if (_loaded)
        {
            Deactivate();
        }
    }

    private async void OnApplicationSuspending(object sender, SuspendingEventArgs args)
    {
        if (!_loaded)
        {
            return;
        }

        var lifetime = _lifetime;
        var dispatcher = TryGetDispatcher();
        if (dispatcher == null || !TryGetThreadAccess(dispatcher, out var hasAccess))
        {
            return;
        }

        if (hasAccess)
        {
            PauseForSuspend(lifetime);
            return;
        }

        SuspendingDeferral? deferral = null;
        try
        {
            deferral = args?.SuspendingOperation?.GetDeferral();
            await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => PauseForSuspend(lifetime));
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"无法暂停视频组件播放：{exception.Message}");
        }
        finally
        {
            try
            {
                deferral?.Complete();
            }
            catch (Exception exception)
            {
                Debug.WriteLine($"无法完成视频组件挂起延迟：{exception.Message}");
            }
        }
    }

    private void PauseForSuspend(int lifetime)
    {
        if (!_loaded || lifetime != _lifetime || _suspended)
        {
            return;
        }

        _suspended = true;
        if (!_usingBackgroundClock)
        {
            _resumeAfterSuspend = _videoPath != null && !_ended;
            if (_resumeAfterSuspend)
            {
                Player.Pause();
            }
        }
        else
        {
            _resumeAfterSuspend = false;
        }

        UpdateAudio();
        Player.Trim();
    }

    private void OnApplicationResuming(object? sender, object args)
    {
        DispatchToUi(() =>
        {
            _suspended = false;
            if (!_usingBackgroundClock)
            {
                if (_ended)
                {
                    TryRestartEndedVideo();
                }
                else if (_resumeAfterSuspend && _videoPath != null)
                {
                    Player.Play();
                }
            }

            _resumeAfterSuspend = false;
            UpdateAudio();
        });
    }

    private void OnPlayerFailed(object? sender, Exception error)
    {
        Debug.WriteLine($"无法播放视频组件：{error.GetBaseException().Message}");
        FailVideo();
    }

    private void OnPlayerLoopBoundary(object? sender, VideoLoopEventArgs args)
    {
        args.Cancel = _usingBackgroundClock
            ? IsPlayOnce
            : IsPlayOnce || IsHostIdle || IsDismissing || _suspended;
    }

    private void OnPlayerEnded(object? sender, EventArgs args)
    {
        _ended = true;
        _resumeAfterSuspend = false;
        UpdateAudio();
    }

    private void OnPlayerSoftwareRenderingChanged(object? sender, EventArgs args) =>
        _videoHost?.ReportSoftwareRendering(this, Player.IsSoftwareRendering);

    private void OnDesktopVisibilityChanged(object? sender, EventArgs args) => UpdateAudio();

    private void UpdateAudio()
    {
        Player.IsMuted = _ended
            || _suspended
            || IsDismissing
            || !IsEffectivelyVisible
            || SettingsInternal is not VideoComponentSettings { EnableSound: true }
            || ((_videoHost as ScenePresenter)?.DesktopVisible ?? _window?.Visible) != true;
    }

    private void FailVideo()
    {
        _failed = true;
        ReleaseVideo();
        UpdatePlaceholder();
        CompleteLoad(false);
    }

    private void ReleaseVideo()
    {
        _videoPath = null;
        _videoUri = null;
        _resumeAfterSuspend = false;
        _ended = false;
        _usingBackgroundClock = false;
        Player.Close();
        Player.UsePrivateClock();
        Player.Visibility = Visibility.Collapsed;
        ClearStaticFrame();
    }

    private void ClearStaticFrame()
    {
        StaticFrameImage.Source = null;
        StaticFrameImage.Visibility = Visibility.Collapsed;
    }

    private void UpdatePlaceholder()
    {
        var showPlaceholder = IsEditing
            && (_failed || SettingsInternal is not VideoComponentSettings settings || string.IsNullOrWhiteSpace(settings.BlobId));
        PlaceholderBorder.Visibility = showPlaceholder ? Visibility.Visible : Visibility.Collapsed;
        if (showPlaceholder)
        {
            PlaceholderText.Text = _failed ? "无法播放视频" : "未选择视频";
        }
    }

    private void CompleteLoad(bool succeeded)
    {
        _loadCompletion?.TrySetResult(succeeded);
    }

    private async Task ApplyRequestAsync(long request, Action apply)
    {
        void RunIfCurrent()
        {
            if (_loaded && request == _loadRequest)
            {
                apply();
            }
        }

        var dispatcher = TryGetDispatcher();
        if (dispatcher == null || !TryGetThreadAccess(dispatcher, out var hasAccess))
        {
            return;
        }

        if (hasAccess)
        {
            RunIfCurrent();
        }
        else
        {
            try
            {
                await dispatcher.RunAsync(CoreDispatcherPriority.Normal, RunIfCurrent);
            }
            catch (Exception exception)
            {
                Debug.WriteLine($"无法调度视频组件更新：{exception.Message}");
            }
        }
    }

    private void DispatchOrRun(Action action)
    {
        var dispatcher = TryGetDispatcher();
        if (dispatcher == null || !TryGetThreadAccess(dispatcher, out var hasAccess))
        {
            return;
        }

        if (hasAccess)
        {
            action();
        }
        else
        {
            DispatchToUi(action);
        }
    }

    private async void DispatchToUi(Action action)
    {
        var dispatcher = TryGetDispatcher();
        if (dispatcher == null)
        {
            return;
        }

        var lifetime = _lifetime;
        try
        {
            await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                if (_loaded && lifetime == _lifetime)
                {
                    action();
                }
            });
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"无法调度视频组件操作：{exception.Message}");
        }
    }

    private CoreDispatcher? TryGetDispatcher()
    {
        try
        {
            return Dispatcher;
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"无法获取视频组件调度器：{exception.Message}");
            return null;
        }
    }

    private static bool TryGetThreadAccess(CoreDispatcher dispatcher, out bool hasAccess)
    {
        try
        {
            hasAccess = dispatcher.HasThreadAccess;
            return true;
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"无法检查视频组件调度器线程权限：{exception.Message}");
            hasAccess = false;
            return false;
        }
    }

    private static ISceneVideoHost? FindAncestorVideoHost(DependencyObject element)
    {
        for (var current = VisualTreeHelper.GetParent(element);
             current != null;
             current = VisualTreeHelper.GetParent(current))
        {
            if (current is ISceneVideoHost host)
            {
                return host;
            }
        }

        return null;
    }

    partial void StartStaticFrameCapture(string path, long request, ref bool handled);
}
