using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.UI.Xaml.Controls;
using OhMyLockScreen.Controls;
using OhMyLockScreen.Controls.Components;
using OhMyLockScreen.Models;
using OhMyLockScreen.Models.Features.Layout;
using OhMyLockScreen.Models.Scene;
using OhMyLockScreen.Services;
using OhMyLockScreen.Services.FeatureHost;
using OhMyLockScreen.Services.Scene;
using OhMyLockScreen.Services.SystemStatus;
using OhMyLockScreen.Shared;
using OhMyLockScreen.Shared.Abstractions.Services.FeatureHost;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using OhMyLockScreen.Shared.Abstractions.Services.SystemStatus;
using OhMyLockScreen.Shared.Controls.Scene;
using OhMyLockScreen.Shared.Controls.UI;
using OhMyLockScreen.Shared.Helpers;
using OhMyLockScreen.Shared.Models.Scene;
using OhMyLockScreen.Shared.Models.SystemStatus;
using OhMyLockScreen.Shared.Services.FeatureHost;
using Windows.Devices.Input;
using Windows.Storage;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Stretch = Windows.UI.Xaml.Media.Stretch;
using VideoView = OhMyLockScreen.VideoSurface.VideoSurface;

internal static class VideoComponentTests
{
    internal static void Run(Action<string, Action> run)
    {
        run("VideoComponentSettings serializes with defaults and provides 640x360 default layout", () =>
        {
            var settings = new VideoComponentSettings
            {
                BlobId = new string('a', 64),
                FileName = "sample.webm",
                Stretch = Stretch.Uniform,
                EnableSound = true,
                PlayOnce = true,
                SyncWithBackgroundClock = true
            };

            using var stream = new MemoryStream();
            ConfigureFileHelper.SaveConfig(stream, settings);
            stream.Position = 0;
            var reloaded = ConfigureFileHelper.LoadConfigUnWrapped<VideoComponentSettings>(stream);

            Check(reloaded.BlobId == settings.BlobId
                && reloaded.FileName == "sample.webm"
                && reloaded.Stretch == Stretch.Uniform
                && reloaded.EnableSound
                && reloaded.PlayOnce
                && reloaded.SyncWithBackgroundClock,
                "VideoComponentSettings failed JSON round-trip.");

            var defaults = new VideoComponentSettings();
            Check(defaults.Stretch == Stretch.UniformToFill
                && !defaults.EnableSound
                && !defaults.PlayOnce
                && !defaults.SyncWithBackgroundClock,
                "Unexpected VideoComponentSettings defaults.");

            var layout = new VideoComponentDefaults().CreateDefaultFeatures()
                .Select(f => f.Settings)
                .OfType<LayoutFeatureSettings>()
                .Single();
            Check(layout.Width == 640 && layout.Height == 360 && !layout.IsAutoWidth && !layout.IsAutoHeight,
                "VideoComponentDefaults did not provide a fixed 640x360 layout.");
        });

        run("VideoComponent plays independently with stretch, audio, play-once, suspend, and placeholder rules", () =>
        {
            using var fixture = new Fixture(withBackgroundVideo: false);
            var component = fixture.MountComponent(new VideoComponentSettings(), isEditing: true);

            Check(component.PlaceholderBorder.Visibility == Visibility.Visible
                && component.PlaceholderText.Text == "未选择视频",
                "Editing placeholder did not show when no video is selected.");

            component.IsEditing = false;
            Check(component.PlaceholderBorder.Visibility == Visibility.Collapsed,
                "Runtime placeholder should remain hidden when no video is selected.");

            component.Settings.BlobId = fixture.ComponentBlobId;
            fixture.Presenter.Dispatcher.Drain();

            var session = component.Player.Session!;
            Check(session.IsPlaying && !session.Audible && component.Player.IsUsingPrivateClock
                && component.Player.Stretch == Stretch.UniformToFill,
                "Independent video did not start playing muted on private clock.");

            component.Settings.Stretch = Stretch.Uniform;
            component.Settings.EnableSound = true;
            Check(component.Player.Stretch == Stretch.Uniform && session.Audible,
                "Stretch or audio toggle did not apply.");

            Window.Current.SetVisible(false);
            Check(!session.Audible, "Hidden window did not mute video component.");
            Window.Current.SetVisible(true);
            Check(session.Audible, "Visible window did not restore video component audio.");

            component.Visibility = Visibility.Collapsed;
            Check(!session.Audible, "Collapsed video component did not mute.");
            component.Visibility = Visibility.Visible;
            Check(session.Audible, "Restored video component visibility did not restore audio.");

            Application.Current!.Suspend();
            Check(!session.IsPlaying && !session.Audible, "Suspend did not pause and mute independent video.");
            Application.Current.Resume();
            fixture.DrainAll();
            Check(session.IsPlaying && session.Audible, "Resume did not restore independent video playback.");

            component.Settings.PlayOnce = true;
            session.Finish();
            Check(!session.IsPlaying && !session.Audible, "PlayOnce did not stop at end.");
            component.Settings.PlayOnce = false;
            Check(session.IsPlaying && session.Audible, "Disabling PlayOnce did not resume looping playback.");
        });

        run("VideoComponent syncs clock, play/pause state, progress, and idle restart with background video", () =>
        {
            using var fixture = new Fixture(withBackgroundVideo: true, monitorIdle: true);
            var bgView = fixture.BackgroundView;
            var bgSession = bgView.Session!;
            Check(bgSession.IsPlaying, "Background video should be playing.");

            bgView.Clock.Advance(TimeSpan.FromSeconds(4));

            var component = fixture.MountComponent(new VideoComponentSettings
            {
                BlobId = fixture.ComponentBlobId,
                EnableSound = true,
                SyncWithBackgroundClock = true
            });

            var session = component.Player.Session!;
            Check(ReferenceEquals(component.Player.Clock, bgView.Clock)
                && !component.Player.IsUsingPrivateClock
                && session.IsPlaying
                && session.Position == TimeSpan.FromSeconds(4),
                "Synced video component did not attach to background clock at current progress.");

            // 背景挂起暂停 -> 组件同步暂停且进度一致；背景恢复 -> 组件同步恢复
            Application.Current!.Suspend();
            fixture.DrainAll();
            Check(!bgSession.IsPlaying && !session.IsPlaying && session.Position == bgView.Clock.Position,
                "Background suspend did not pause synced video component.");

            Application.Current.Resume();
            fixture.DrainAll();
            Check(bgSession.IsPlaying && session.IsPlaying,
                "Background resume did not resume synced video component.");

            // 背景空闲边界停播 -> 共享时钟暂停 -> 组件同步暂停；输入唤醒背景重播 -> 组件同步归零并恢复
            bgView.Clock.Advance(TimeSpan.FromSeconds(3));
            fixture.IdleClock.Advance(TimeSpan.FromMinutes(5));
            bgSession.Finish();
            fixture.DrainAll();
            Check(!bgSession.IsPlaying && !session.IsPlaying && session.Position == TimeSpan.FromSeconds(7),
                "Background idle pause did not pause synced video component at the same position.");

            fixture.Input.MovePointer(new Pointer(1, PointerDeviceType.Mouse), default, 1, handled: true);
            fixture.DrainAll();
            Check(bgSession.IsPlaying && session.IsPlaying && session.Position == TimeSpan.Zero,
                "Background idle wake did not restart synced video component from zero.");

            // 组件卸载不能暂停或篡改背景共享时钟
            bgView.Clock.Advance(TimeSpan.FromSeconds(2));
            component.Unload();
            Check(bgSession.IsPlaying && bgView.Clock.Position == TimeSpan.FromSeconds(2),
                "Unloading synced component unexpectedly paused or reset background clock.");
        });

        run("VideoComponent sync aligns with already-paused background and falls back when background is not video", () =>
        {
            using var fixture = new Fixture(withBackgroundVideo: true);
            fixture.Scene.Background.PlayOnce = true;
            var bgView = fixture.BackgroundView;
            bgView.Clock.Advance(TimeSpan.FromSeconds(6));
            bgView.Session!.Finish();
            fixture.Presenter.Dispatcher.Drain();
            Check(!bgView.Session.IsPlaying, "Background PlayOnce should be paused at end.");

            // 背景已暂停后再挂载同步组件：应停留在相同进度且保持暂停
            var component = fixture.MountComponent(new VideoComponentSettings
            {
                BlobId = fixture.ComponentBlobId,
                SyncWithBackgroundClock = true
            });
            var session = component.Player.Session!;
            Check(ReferenceEquals(component.Player.Clock, bgView.Clock)
                && !session.IsPlaying
                && session.Position == TimeSpan.FromSeconds(6),
                "Synced component loaded after background pause did not stay paused at background progress.");

            // 背景切为静态图片 -> 自动回退到独立时钟并开始播放
            fixture.Scene.Background.Mode = BackgroundMode.Image;
            fixture.DrainAll();
            Check(component.Player.IsUsingPrivateClock && session.IsPlaying,
                "Component did not fall back to private clock when background left video mode.");

            // 背景重新切回视频 -> 自动重新绑定背景时钟
            fixture.Scene.Background.PlayOnce = false;
            fixture.Scene.Background.Mode = BackgroundMode.Video;
            fixture.DrainAll();
            Check(ReferenceEquals(component.Player.Clock, bgView.Clock)
                && !component.Player.IsUsingPrivateClock
                && session.IsPlaying,
                "Component did not re-attach to background clock when background video returned.");
        });

        run("Independent VideoComponent follows ScenePresenter idle pause and skips playback in screenshot mode", () =>
        {
            using var fixture = new Fixture(withBackgroundVideo: false, monitorIdle: true);
            var component = fixture.MountComponent(new VideoComponentSettings
            {
                BlobId = fixture.ComponentBlobId
            });
            var session = component.Player.Session!;
            Check(session.IsPlaying, "Independent component should play.");

            fixture.IdleClock.Advance(TimeSpan.FromMinutes(5));
            session.Finish();
            fixture.DrainAll();
            Check(!session.IsPlaying, "Independent component did not pause at loop boundary when idle.");

            fixture.Input.MovePointer(new Pointer(1, PointerDeviceType.Mouse), default, 1, handled: true);
            fixture.DrainAll();
            Check(session.IsPlaying, "Input activity did not wake idle independent video component.");

            // 离屏截图模式不创建实时播放会话
            var capturePresenter = new ScenePresenter
            {
                Scene = fixture.Scene,
                SkipVideoPlayback = true
            };
            capturePresenter.Load();
            capturePresenter.Dispatcher.Drain();
            try
            {
                var captureComponent = new VideoComponent
                {
                    BlobUriConverter = capturePresenter.BlobUriConverter,
                    VisualParent = capturePresenter
                };
                captureComponent.SetTestSettings(new VideoComponentSettings { BlobId = fixture.ComponentBlobId });
                captureComponent.Load();
                capturePresenter.Dispatcher.Drain();
                Check(captureComponent.Player.Session == null
                    && captureComponent.Player.Visibility == Visibility.Collapsed,
                    "Screenshot capture mode unexpectedly started live VideoSurface playback.");
                captureComponent.Unload();
            }
            finally
            {
                capturePresenter.Unload();
            }
        });

        run("Software rendering fallback shows a single persistent warning toast for video background and video components", () =>
        {
            using var fixture = new Fixture(withBackgroundVideo: true);
            var host = new WindowToastHost(Window.Current, new Frame());
            Window.Current.Content = host;
            try
            {
                fixture.Presenter.VisualParent = host;

                fixture.BackgroundView.SetSoftwareRendering(true);
                fixture.DrainAll();
                Check(host.Toasts.Messages.Count == 1,
                    "Expected a warning toast when video background falls back to software rendering.");
                var toast = host.Toasts.Messages[0];
                Check(toast.Severity == InfoBarSeverity.Warning && !toast.AutoClose && toast.CanUserClose,
                    "Software rendering toast must be a user-closable non-auto-closing warning.");

                // 同一场景内视频组件也回退到软件渲染时不重复弹出第二条 toast
                var component = fixture.MountComponent(new VideoComponentSettings { BlobId = fixture.ComponentBlobId });
                component.Player.SetSoftwareRendering(true);
                fixture.DrainAll();
                Check(host.Toasts.Messages.Count == 1 && ReferenceEquals(host.Toasts.Messages[0], toast),
                    "Duplicate software rendering warning toast was shown.");

                // 关闭视频背景后，仍有视频组件处于软件渲染，警告应保持显示
                fixture.Scene.Background.Mode = BackgroundMode.None;
                fixture.DrainAll();
                Check(host.Toasts.Messages.Count == 1 && toast.IsOpen,
                    "Warning toast closed while a video component was still using software rendering.");

                // 卸载视频组件后，场景不再有软件渲染视频，警告自动关闭
                component.Unload();
                fixture.DrainAll();
                Check(!toast.IsOpen && host.Toasts.Messages.Count == 0,
                    "Warning toast did not close after all software-rendering videos stopped.");

                // 仅存在视频组件回退软件渲染时也应弹出不自动关闭的警告
                var standalone = fixture.MountComponent(new VideoComponentSettings { BlobId = fixture.ComponentBlobId });
                standalone.Player.SetSoftwareRendering(true);
                fixture.DrainAll();
                Check(host.Toasts.Messages.Count == 1
                    && host.Toasts.Messages[0].Severity == InfoBarSeverity.Warning
                    && !host.Toasts.Messages[0].AutoClose,
                    "Expected a persistent warning toast when a video component falls back to software rendering.");

                // 场景卸载时清理警告
                fixture.Presenter.Unload();
                fixture.DrainAll();
                Check(host.Toasts.Messages.Count == 0,
                    "Unloading ScenePresenter did not close the software rendering warning toast.");
            }
            finally
            {
                host.Clear();
                Window.Current.Content = null;
            }
        });
    }

    private sealed class Fixture : IDisposable
    {
        private readonly SettingsService _settings;
        private readonly SceneService _scenes;
        private readonly SceneBlobStorageService _blobs;
        private readonly List<VideoComponent> _components = [];

        public Application Application { get; } = new();
        public ManualClock IdleClock { get; } = new();
        public BatterySource Battery { get; } = new();
        public UIElement Input { get; } = new Windows.UI.Xaml.Controls.Grid();
        public SceneSettings Scene { get; }
        public ScenePresenter Presenter { get; }
        public VideoView BackgroundView => (VideoView)Presenter.BackgroundLayerElement.Children.Single();
        public string BackgroundBlobId { get; }
        public string ComponentBlobId { get; }

        public Fixture(bool withBackgroundVideo, bool monitorIdle = false)
        {
            Window.Current.SetVisible(true);
            var directory = ApplicationData.Current.LocalFolder.Path;
            _settings = new SettingsService(NullLogger<SettingsService>.Instance, Path.Combine(directory, "Settings.json"));
            _settings.LoadSettingsAsync().GetAwaiter().GetResult();
            _settings.Settings.VideoIdlePauseMode = VideoIdlePauseMode.Always;
            _settings.Settings.VideoIdleTimeoutMinutes = 5;

            _scenes = new SceneService(_settings, NullLogger<SceneService>.Instance, directory);
            _scenes.Initialize();
            _blobs = new SceneBlobStorageService(_scenes);

            IAppHost.Host = new HostBuilder()
                .ConfigureLogging(logging => logging.AddDebug())
                .ConfigureServices(services =>
                {
                    services.AddSingleton(_settings);
                    services.AddSingleton<TimeProvider>(IdleClock);
                    services.AddSingleton<ISystemStatusSource>(Battery);
                    services.AddSingleton<ISystemStatusService, SystemStatusService>();
                    services.AddSingleton<ISceneService>(_scenes);
                    services.AddSingleton<ISceneBlobStorageService>(_blobs);
                    services.AddSingleton<FeatureRegistryService>();
                    services.AddSingleton<IFeatureService, FeatureService>();
                })
                .Build();

            Scene = new SceneSettings { SceneId = _scenes.ActiveSceneId };
            BackgroundBlobId = AddVideo("bg-video");
            ComponentBlobId = AddVideo("component-video");
            Scene.Background.Mode = withBackgroundVideo ? BackgroundMode.Video : BackgroundMode.None;
            Scene.Background.BlobId = withBackgroundVideo ? BackgroundBlobId : null;

            Presenter = new ScenePresenter { Scene = Scene };
            if (monitorIdle)
            {
                Presenter.ParallaxInputSurface = Input;
                Presenter.VideoIdleTimeout = VideoIdlePolicy.Observe();
            }

            Presenter.Load();
            Presenter.Dispatcher.Drain();
        }

        private string AddVideo(string contents)
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(contents));
            return _blobs.ImportAsync(Scene.SceneId, stream).GetAwaiter().GetResult();
        }

        public VideoComponent MountComponent(VideoComponentSettings settings, bool isEditing = false)
        {
            var component = new VideoComponent
            {
                BlobUriConverter = Presenter.BlobUriConverter,
                IsEditing = isEditing,
                VisualParent = Presenter
            };
            component.SetTestSettings(settings);
            _components.Add(component);
            component.Load();
            DrainAll();
            return component;
        }

        public void DrainAll()
        {
            Presenter.Dispatcher.Drain();
            foreach (var component in _components)
            {
                component.Dispatcher.Drain();
            }
        }

        public void Dispose()
        {
            foreach (var component in _components)
            {
                component.Unload();
            }

            Presenter.Unload();
            _scenes.Dispose();
            _settings.Dispose();
        }
    }

    private sealed class ManualClock : TimeProvider
    {
        private long _ticks = TimeSpan.TicksPerSecond;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;
        public void Advance(TimeSpan delta) => _ticks += delta.Ticks;
    }

    private sealed class BatterySource : ISystemStatusSource
    {
        public IDisposable Watch(SystemStatusKind kind, Action<SystemStatusSnapshot> publish)
        {
            publish(new SystemStatusSnapshot
            {
                Availability = SystemStatusAvailability.Available,
                IsPluggedIn = false
            });
            return new NoopDisposable();
        }
    }

    private sealed class NoopDisposable : IDisposable
    {
        public void Dispose() { }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new Exception(message);
        }
    }
}
