using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Reactive.Disposables;
using LibVLCSharp.Platforms.Windows;
using LibVLCSharp.Shared;
using OhMyLockScreen.Shared.Models.Scene;
using Windows.ApplicationModel;
using Windows.Storage;
using Windows.UI.Core;
using Windows.UI.Xaml;

namespace OhMyLockScreen.Shared.Controls.Scene;

public sealed partial class ScenePresenter
{
    internal bool SkipVideoPlayback { get; set; }

    private SceneSettings? _subscribedScene;
    private BackgroundSettings? _subscribedBackground;
    private Application? _backgroundApplication;
    private BackgroundVideoView? _videoView;
    private LibVLC? _libVlc;
    private MediaPlayer? _backgroundPlayer;
    private IDisposable? _backgroundEvents;
    private string? _backgroundPath;
    private Uri? _backgroundUri;
    private string[]? _swapChainOptions;
    private bool _backgroundSuspended;
    private bool _resumeBackground;
    private bool _backgroundEnded;
    private int _backgroundLifetime;
    private long _backgroundRequest;

    private void AttachBackground()
    {
        _backgroundLifetime++;
        _backgroundApplication = Application.Current;
        if (_backgroundApplication != null)
        {
            _backgroundApplication.Suspending += OnBackgroundSuspending;
            _backgroundApplication.Resuming += OnBackgroundResuming;
        }

        BackgroundLayer.SizeChanged += OnBackgroundSizeChanged;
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

        BackgroundLayer.SizeChanged -= OnBackgroundSizeChanged;
        UpdateBackgroundSubscriptions();
        DetachSystemBackground();
        ReleaseBackground();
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
            return;
        }

        try
        {
            var uri = BlobUriConverter?.Resolve(scene.Background.BlobId)
                ?? throw new FileNotFoundException("背景视频资产不存在。");

            if (_videoView != null && uri == _backgroundUri)
            {
                UpdateVideoIdleMonitoring();
                UpdateBackgroundCrop();
                TryRestartEndedVideo();
                UpdateBackgroundAudio();
                return;
            }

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
        _videoView = new BackgroundVideoView { IsHitTestVisible = false };
        _videoView.Initialized += OnBackgroundInitialized;
        _videoView.Releasing += OnBackgroundReleasing;
        _videoView.Failed += OnBackgroundInitializationFailed;
        UpdateVideoIdleMonitoring();
        BackgroundLayer.Visibility = Visibility.Visible;
        BackgroundLayer.Children.Add(_videoView);
    }

    private void OnBackgroundInitialized(object? sender, InitializedEventArgs args)
    {
        if (!IsActive || !ReferenceEquals(sender, _videoView))
        {
            return;
        }

        ReleaseBackgroundPlayer();
        _swapChainOptions = args.SwapChainOptions;
        StartBackgroundPlayer();
    }

    private void OnBackgroundReleasing(object? sender, EventArgs args)
    {
        if (ReferenceEquals(sender, _videoView))
        {
            _swapChainOptions = null;
            ReleaseBackgroundPlayer();
        }
    }

    private void OnBackgroundInitializationFailed(object? sender, string message)
    {
        if (ReferenceEquals(sender, _videoView))
        {
            FailBackground(message);
        }
    }

    private void StartBackgroundPlayer()
    {
        if (_backgroundSuspended || _swapChainOptions == null || _backgroundPath == null || _videoView == null)
        {
            return;
        }

        try
        {
            _libVlc = new LibVLC(_swapChainOptions);
            var player = new MediaPlayer(_libVlc);
            _backgroundPlayer = player;
            // LibVLCSharp sends its internal event manager as sender, not the player.
            EventHandler<EventArgs> onError = (_, _) => OnBackgroundPlaybackError(player);
            EventHandler<EventArgs> onEnd = (_, _) => OnBackgroundEndReached(player);
            EventHandler<MediaPlayerVoutEventArgs> onOutput = (_, args) => OnBackgroundVideoOutput(player, args);
            EventHandler<MediaPlayerESAddedEventArgs> onTrackAdded = (_, args) => OnBackgroundTrackAdded(player, args);
            player.EncounteredError += onError;
            player.EndReached += onEnd;
            player.Vout += onOutput;
            player.ESAdded += onTrackAdded;
            _backgroundEvents = Disposable.Create(() =>
            {
                player.EncounteredError -= onError;
                player.EndReached -= onEnd;
                player.Vout -= onOutput;
                player.ESAdded -= onTrackAdded;
            });
            player.SetVideoTitleDisplay(Position.Disable, 0);
            _videoView.MediaPlayer = player;

            using var media = new Media(_libVlc, _backgroundPath, FromType.FromPath);
            // VLC's WinRT output ignores Mute before opening and later mutes the whole audio session.
            // Disable automatic selection on every Play, then select audio per player when tracks arrive.
            media.AddOption(":audio-language=none");
            UpdateBackgroundCrop();
            if (!player.Play(media))
            {
                FailBackground("无法播放背景视频：播放器无法启动。");
            }
        }
        catch (Exception exception)
        {
            FailBackground($"无法播放背景视频：{exception.Message}");
        }
    }

    private void OnBackgroundTrackAdded(MediaPlayer player, MediaPlayerESAddedEventArgs args)
    {
        if (args.Type != TrackType.Audio)
        {
            return;
        }

        DispatchBackground(() =>
        {
            if (ReferenceEquals(player, _backgroundPlayer))
            {
                UpdateBackgroundAudio();
            }
        });
    }

    private void UpdateBackgroundAudio()
    {
        if (_backgroundPlayer is not { } player)
        {
            return;
        }

        var enableSound = !_backgroundEnded && Scene?.Background.EnableSound == true
            && _viewWindow?.Visible == true && !IsDismissing;
        if (player.AudioTrack >= 0)
        {
            if (!enableSound)
            {
                player.SetAudioTrack(-1);
            }
        }
        else if (enableSound)
        {
            foreach (var track in player.AudioTrackDescription)
            {
                if (track.Id >= 0 && player.SetAudioTrack(track.Id))
                {
                    break;
                }
            }
        }
    }

    private void OnBackgroundEndReached(MediaPlayer player)
    {
        // Stop/Play must run outside libvlc's input callback to avoid deadlocks.
        DispatchBackground(() =>
        {
            if (!_backgroundEnded && ReferenceEquals(player, _backgroundPlayer)
                && player.State is VLCState.Ended or VLCState.Stopped)
            {
                _backgroundEnded = true;
                _resumeBackground = false;
                TryRestartEndedVideo();
                if (_backgroundEnded)
                {
                    _videoView?.HoldFrame(true);
                    UpdateBackgroundAudio();
                }
            }
        });
    }

    private void TryRestartEndedVideo()
    {
        if (!_backgroundEnded || _backgroundSuspended || IsDismissing || _backgroundPlayer is not { } player
            || PlayVideoOnce || IsVideoIdle)
        {
            return;
        }

        try
        {
            player.Stop();
            _backgroundEnded = false;
            _videoView?.HoldFrame(false);
            UpdateBackgroundCrop();
            if (!player.Play())
            {
                FailBackground("无法播放背景视频：播放器无法重新启动。");
            }
        }
        catch (Exception exception)
        {
            FailBackground($"无法播放背景视频：{exception.Message}");
        }
    }

    private void OnBackgroundPlaybackError(MediaPlayer player)
    {
        // Always leave the native callback before stopping or disposing libvlc.
        DispatchBackground(() =>
        {
            if (ReferenceEquals(player, _backgroundPlayer))
            {
                FailBackground("无法播放背景视频：libvlc 无法解码或读取此视频。");
            }
        });
    }

    private void OnBackgroundVideoOutput(MediaPlayer player, MediaPlayerVoutEventArgs args)
    {
        if (args.Count == 0)
        {
            return;
        }

        DispatchBackground(() =>
        {
            if (ReferenceEquals(player, _backgroundPlayer) && player.VoutCount > 0)
            {
                UpdateBackgroundCrop();
            }
        });
    }

    private void OnBackgroundSizeChanged(object sender, SizeChangedEventArgs args) => UpdateBackgroundCrop();

    private void UpdateBackgroundCrop()
    {
        if (_backgroundEnded || _backgroundPlayer is not { } player || _videoView == null)
        {
            return;
        }

        if (_videoView.UseFullFrame(PlayVideoOnce || _videoIdleTimeout.HasValue))
        {
            player.CropGeometry = string.Empty;
        }
        else if (BackgroundLayer.ActualWidth > 0 && BackgroundLayer.ActualHeight > 0)
        {
            var width = Math.Max(1, (int)Math.Round(BackgroundLayer.ActualWidth));
            var height = Math.Max(1, (int)Math.Round(BackgroundLayer.ActualHeight));
            player.CropGeometry = string.Create(CultureInfo.InvariantCulture, $"{width}:{height}");
        }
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
        ResetParallaxMotion();
        _resumeBackground = _backgroundPlayer?.State is VLCState.Opening or VLCState.Buffering or VLCState.Playing;
        if (_resumeBackground)
        {
            _backgroundPlayer?.SetPause(true);
        }

        _videoView?.Trim();
    }

    private void OnBackgroundResuming(object? sender, object args)
    {
        DispatchBackground(() =>
        {
            _backgroundSuspended = false;
            UpdateParallaxTarget();
            if (_backgroundPlayer == null)
            {
                StartBackgroundPlayer();
            }
            else if (_backgroundEnded)
            {
                TryRestartEndedVideo();
            }
            else if (_resumeBackground)
            {
                _backgroundPlayer.SetPause(false);
            }

            _resumeBackground = false;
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
        BackgroundFailed?.Invoke(this, message);
    }

    private void ReleaseBackgroundPlayer()
    {
        var player = _backgroundPlayer;
        _backgroundPlayer = null;
        var events = _backgroundEvents;
        _backgroundEvents = null;
        events?.Dispose();
        if (_videoView != null)
        {
            _videoView.MediaPlayer = null;
        }

        var libVlc = _libVlc;
        _libVlc = null;
        _resumeBackground = false;
        _backgroundEnded = false;
        try
        {
            if (player != null)
            {
                try
                {
                    player.Stop();
                }
                finally
                {
                    player.Dispose();
                }
            }
        }
        finally
        {
            libVlc?.Dispose();
        }
    }

    private void ReleaseBackground()
    {
        StopVideoIdleMonitoring();
        var view = _videoView;
        try
        {
            ReleaseBackgroundPlayer();
        }
        finally
        {
            _videoView = null;
            _backgroundPath = null;
            _backgroundUri = null;
            _swapChainOptions = null;
            ClearWallpaperImage();
            BackgroundLayer.Visibility = Visibility.Collapsed;
            if (view != null)
            {
                view.Initialized -= OnBackgroundInitialized;
                view.Releasing -= OnBackgroundReleasing;
                view.Failed -= OnBackgroundInitializationFailed;
                try
                {
                    view.Dispose();
                }
                finally
                {
                    BackgroundLayer.Children.Remove(view);
                }
            }
        }
    }
}
