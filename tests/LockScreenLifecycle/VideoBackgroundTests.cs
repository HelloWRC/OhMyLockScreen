using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System.Runtime.InteropServices;
using System.Text;
using OhMyLockScreen.Controls;
using OhMyLockScreen.Models;
using OhMyLockScreen.Services;
using OhMyLockScreen.Services.SystemStatus;
using OhMyLockScreen.Shared.Abstractions.Services.SystemStatus;
using OhMyLockScreen.Shared.Models.SystemStatus;
using Windows.Devices.Input;
using Windows.System;
using Windows.UI.Xaml.Input;
using OhMyLockScreen.Services.FeatureHost;
using OhMyLockScreen.Services.Scene;
using OhMyLockScreen.Shared;
using OhMyLockScreen.Shared.Abstractions.Services.FeatureHost;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using OhMyLockScreen.Shared.Controls.Scene;
using OhMyLockScreen.Shared.Helpers;
using OhMyLockScreen.Shared.Models.Scene;
using OhMyLockScreen.Shared.Services.FeatureHost;
using Windows.Storage;
using Windows.Foundation;
using Windows.UI.Xaml;
using VideoView = OhMyLockScreen.VideoSurface.VideoSurface;

internal static class VideoBackgroundTests
{
    internal static void Run(Action<string, Action> run)
    {
        run("Old settings and scenes inherit battery-only idle pause and looping playback", () =>
        {
            using var settingsJson = new MemoryStream("""{"EnableMicaBackdrop":false}"""u8.ToArray());
            using var sceneJson = new MemoryStream("""{"Background":{"Mode":1,"EnableSound":true}}"""u8.ToArray());
            var settings = ConfigureFileHelper.LoadConfigUnWrapped<Settings>(settingsJson);
            var scene = ConfigureFileHelper.LoadConfigUnWrapped<SceneSettings>(sceneJson);
            Check(!settings.EnableMicaBackdrop && settings.VideoIdlePauseMode == VideoIdlePauseMode.OnBattery
                && settings.VideoIdleTimeoutMinutes == 5 && scene.Background.EnableSound && !scene.Background.PlayOnce,
                "Legacy configuration lost existing values or did not inherit video defaults.");
        });

        run("Idle policy defaults, persists separately and tracks replacement settings", () =>
        {
            using var fixture = new Fixture(monitor: true);
            var service = fixture.Settings;
            Check(service.Settings.VideoIdlePauseMode == VideoIdlePauseMode.OnBattery
                && service.Settings.VideoIdleTimeoutMinutes == 5 && !fixture.Scene.Background.PlayOnce,
                "Wrong video defaults.");
            service.Settings.VideoIdleTimeoutMinutes = 0;
            service.Settings.VideoIdlePauseMode = VideoIdlePauseMode.Always;
            var previous = service.Settings;
            service.ReloadSettings();
            previous.VideoIdlePauseMode = VideoIdlePauseMode.Never;
            Check(service.Settings.VideoIdleTimeoutMinutes == 1
                && service.Settings.VideoIdlePauseMode == VideoIdlePauseMode.Always, "Timeout was not clamped and persisted.");

            var player = fixture.View.Session!;
            fixture.Clock.Advance(TimeSpan.FromMinutes(1));
            player.Finish();
            fixture.Presenter.Dispatcher.Drain();
            Check(!player.IsPlaying, "Settings reload lost the one-minute threshold.");
            service.Settings.VideoIdleTimeoutMinutes = 2;
            fixture.Presenter.Dispatcher.Drain();
            Check(player.Cycles == 2, "Increasing the timeout did not wake the ended video.");
            fixture.Clock.Advance(TimeSpan.FromMinutes(1));
            player.Finish();
            fixture.Presenter.Dispatcher.Drain();
            Check(!player.IsPlaying, "New timeout not applied.");
            service.Settings.VideoIdlePauseMode = VideoIdlePauseMode.Never;
            fixture.Presenter.Dispatcher.Drain();
            Check(player.Cycles == 3 && service.Settings.VideoIdleTimeoutMinutes == 2, "Never lost timeout or kept video idle.");
            fixture.Clock.Advance(TimeSpan.FromHours(1));
            player.Finish();
            fixture.Presenter.Dispatcher.Drain();
            Check(player.Cycles == 4, "Never paused the loop.");
        });

        run("Play once retains the frame across activity, power and resume until the next session", () =>
        {
            using var fixture = new Fixture(monitor: true);
            fixture.Scene.Background.PlayOnce = true;
            fixture.Scene.Background.EnableSound = true;
            var view = fixture.View;

            var player = view.Session!;

            fixture.Presenter.Dispatcher.Drain();
            Check(player.Audible, "First play unexpectedly muted.");
            player.Finish();
            player.Finish();
            fixture.Presenter.Dispatcher.Drain();
            fixture.Input.MovePointer(new Pointer(1, PointerDeviceType.Mouse), default, 1, handled: true);
            fixture.Input.PressKey(VirtualKey.A);
            fixture.Battery.SetPower(pluggedIn: true);
            fixture.Settings.Settings.VideoIdlePauseMode = VideoIdlePauseMode.Never;
            fixture.Application.Suspend();
            fixture.Application.Resume();

            fixture.Presenter.Dispatcher.Drain();
            Check(ReferenceEquals(view, fixture.View) && !player.IsPlaying && player.Cycles == 1
                && !player.Audible && !player.IsDisposed,
                "Play once restarted, lost its surface or restored audio.");
            fixture.Presenter.Unload();
            fixture.Presenter.Load();

            Check(fixture.View.Session!.IsPlaying && player.IsDisposed, "Next session did not play once again.");
        });

        run("Activity resets the idle deadline, and handled pointer and keyboard input wake the loop", () =>
        {
            using var fixture = new Fixture(monitor: true);

            var player = fixture.View.Session!;
            var mouse = new Pointer(1, PointerDeviceType.Mouse);
            var input = fixture.Input;
            var timeout = TimeSpan.FromMinutes(5);
            fixture.Clock.Advance(timeout - TimeSpan.FromTicks(1));
            player.Finish();
            fixture.Presenter.Dispatcher.Drain();
            Check(player.Cycles == 2, "Paused before reaching the timeout.");
            fixture.Clock.Advance(TimeSpan.FromSeconds(1));
            Check(player.IsPlaying, "Video was cut off mid-cycle.");
            Check(input.PressKey(VirtualKey.A, handled: true).Handled, "Changed consumed key input.");
            player.Finish();
            fixture.Presenter.Dispatcher.Drain();
            Check(player.Cycles == 3, "Activity before the end did not cancel the pause.");

            Action[] actions =
            [
                () => input.MovePointer(mouse, default, 1, handled: true),
                () => input.PressPointer(PointerDeviceType.Mouse, handled: true),
                () => input.WheelPointer(mouse),
                () => input.PressPointer(PointerDeviceType.Touch, handled: true),
                () => input.PressPointer(PointerDeviceType.Pen, handled: true),
                () => input.ReleasePointer(mouse),
                () => input.PressKey(VirtualKey.A, handled: true)
            ];
            foreach (var action in actions)
            {
                var count = player.Cycles;
                fixture.Clock.Advance(timeout);
                player.Finish();
                fixture.Presenter.Dispatcher.Drain();
                Check(!player.IsPlaying && player.Cycles == count, "Exactly five minutes did not pause at the end.");
                action();
                fixture.Presenter.Dispatcher.Drain();
                Check(player.IsPlaying && player.Cycles == count + 1, "Input did not restart exactly once.");
            }
        });

        run("Battery mode honors availability and external power, and releases subscriptions", () =>
        {
            using var fixture = new Fixture(monitor: true);

            var player = fixture.View.Session!;
            fixture.Clock.Advance(TimeSpan.FromMinutes(6));
            foreach (var availability in new[] { SystemStatusAvailability.Unavailable, SystemStatusAvailability.Missing })
            {
                fixture.Battery.SetPower(false, availability);
                player.Finish();
                fixture.Presenter.Dispatcher.Drain();
                Check(player.IsPlaying, "Missing battery data was treated as battery operation.");
            }
            fixture.Battery.SetPower(false);
            player.Finish();
            fixture.Presenter.Dispatcher.Drain();
            Check(!player.IsPlaying, "Battery operation did not pause.");
            fixture.Application.Suspend();
            fixture.Battery.SetPower(true);
            fixture.Presenter.Dispatcher.Drain();
            Check(!player.IsPlaying, "Power change restarted video during suspension.");
            fixture.Application.Resume();
            fixture.Presenter.Dispatcher.Drain();
            Check(player.IsPlaying, "Power change did not restore the loop after resume.");
            fixture.Battery.SetPower(false);
            player.Finish();
            fixture.Presenter.Dispatcher.Drain();
            fixture.Battery.SetPower(true);
            fixture.Presenter.Dispatcher.Drain();
            Check(player.IsPlaying && player.Cycles == 5, "Connecting power did not restart the loop.");
            fixture.Presenter.Unload();
            Check(!fixture.Battery.Watching && fixture.Input.HandledInputSubscribers == 0, "Unloaded video retained listeners.");
        });

        run("Video replacement and scene switches reset idle time", () =>
        {
            using var fixture = new Fixture(monitor: true);

            fixture.Clock.Advance(TimeSpan.FromMinutes(6));
            fixture.Scene.Background.BlobId = fixture.AddVideo("new");

            var player = fixture.View.Session!;
            player.Finish();
            fixture.Presenter.Dispatcher.Drain();
            Check(player.IsPlaying, "Replacement inherited the old idle timeout.");
            fixture.Clock.Advance(TimeSpan.FromMinutes(6));
            player.Finish();
            fixture.Presenter.Dispatcher.Drain();
            Check(!player.IsPlaying, "Replacement did not monitor activity.");
            fixture.Presenter.Scene = fixture.CreateVideoScene();

            var next = fixture.View.Session!;
            next.Finish();
            fixture.Presenter.Dispatcher.Drain();
            Check(next.IsPlaying && player.IsDisposed, "Scene switch retained the old pause state.");
            _ = fixture.Presenter.PlayUnlockAnimationAsync();
            Check(!fixture.Battery.Watching, "Dismissing view retained battery monitoring.");
        });

        run("Editor keeps one session through hold, resize and returning to looping", () =>
        {
            using var fixture = new Fixture(monitor: true, editing: true);
            var view = fixture.View;
            var player = view.Session!;
            fixture.Scene.Background.PlayOnce = true;
            player.Finish();
            fixture.Presenter.BackgroundLayerElement.Resize(1080, 1920);
            Check(!player.IsPlaying && !view.IsLooping && !player.IsDisposed, "Editor lost the held frame.");
            fixture.Scene.Background.PlayOnce = false;
            fixture.Clock.Advance(TimeSpan.FromHours(1));
            player.Finish();
            Check(player.Cycles == 3 && player.IsPlaying && !fixture.Battery.Watching, "Editor did not loop.");
        });

        run("Video failure closes the session and reports once", () =>
        {
            using var fixture = new Fixture();
            var failures = 0;
            fixture.Presenter.BackgroundFailed += (_, _) => failures++;
            var session = fixture.View.Session!;
            session.Fail();
            session.Fail();
            Check(failures == 1 && session.IsDisposed && fixture.View.Source == null, "Failure leaked playback.");
        });

        run("Repeated video toggles and scene changes detach prior models and sessions", () =>
        {
            using var fixture = new Fixture();
            var old = fixture.Scene;
            for (var cycle = 0; cycle < 24; cycle++)
            {
                var session = fixture.View.Session!;
                old.Background.Mode = BackgroundMode.None;
                Check(session.IsDisposed && fixture.View.Source == null, "Disabling playback retained a session.");
                old.Background.Mode = BackgroundMode.Video;
                Check(fixture.View.Source == fixture.VideoPath, "Wrong blob path.");
            }
            var previous = fixture.View.Session!;
            fixture.Presenter.Scene = fixture.CreateVideoScene();
            old.Background.Mode = BackgroundMode.None;
            previous.Fail();
            previous.Finish();
            Check(previous.IsDisposed && fixture.View.Session!.IsPlaying, "Old scene affected replacement.");
        });

        run("Audio respects the latest setting, window visibility and dismissal", () =>
        {
            using var fixture = new Fixture();
            fixture.Scene.Background.EnableSound = true;

            var player = fixture.View.Session!;

            fixture.Scene.Background.EnableSound = false;
            fixture.Presenter.Dispatcher.Drain();
            Check(!player.Audible, "A queued audio callback overrode the current setting.");

            Window.Current.SetVisible(false);
            fixture.Scene.Background.EnableSound = true;
            Check(!player.Audible, "A hidden window started playing sound.");
            Window.Current.SetVisible(true);
            Check(player.Audible, "A visible window did not recover enabled audio.");
            Window.Current.SetVisible(false);
            Check(!player.Audible, "A hidden window kept playing sound.");
            Window.Current.SetVisible(true);
            _ = fixture.Presenter.PlayUnlockAnimationAsync();
            Check(!player.Audible, "Dismissing the scene left audio playing.");

            fixture.Presenter.Dispatcher.Drain();
            Check(!player.Audible && player.Cycles == 1, "Late discovery restored dismissed audio.");
            fixture.Presenter.Unload();
            Check(Window.Current.VisibilitySubscribers == 0, "The unloaded player retained its window.");
        });

        run("Disabling video, clearing source and clearing the scene remove playback", () =>
        {
            using var fixture = new Fixture();

            var first = fixture.View.Session!;
            fixture.Scene.Background.Mode = BackgroundMode.None;
            Check(first.IsDisposed && fixture.View.Source == null,
                "Disabling video kept playback alive.");
            fixture.Scene.Background.Mode = BackgroundMode.Video;

            var second = fixture.View.Session!;
            fixture.Scene.Background.BlobId = null;
            Check(second.IsDisposed && fixture.View.Source == null,
                "An empty source kept playback alive.");
            fixture.Presenter.Scene = null;
            Check(fixture.Presenter.BackgroundLayerElement.Visibility == Visibility.Collapsed,
                "A null scene did not hide video.");
        });

        run("Changing parallax strength leaves pending and playing video intact", () =>
        {
            using var fixture = new Fixture();
            var blobId = fixture.AddVideo("parallax-video");
            var opens = 0;
            var open = new TaskCompletionSource<StorageFile>();
            StorageFile.OpenFromApplicationUri = _ =>
            {
                opens++;
                return open.Task;
            };
            try
            {
                fixture.Scene.Background.BlobId = blobId;
                fixture.Scene.Background.ParallaxStrength = 200;
                open.SetResult(new StorageFile { Path = fixture.GetBlobPath(blobId) });
                fixture.Presenter.Dispatcher.Drain();
                var view = fixture.View;

                var player = view.Session!;
                fixture.Scene.Background.ParallaxStrength = 0;
                Check(opens == 1 && ReferenceEquals(fixture.View, view) && ReferenceEquals(view.Session, player)
                    && player.IsPlaying && player.Cycles == 1,
                    "Slider changes reopened the video or replaced the player.");
            }
            finally
            {
                StorageFile.OpenFromApplicationUri = null;
            }
        });

        run("A pending blob open cannot restore video after a scene switch", () =>
        {
            using var fixture = new Fixture();
            var blobId = fixture.AddVideo("pending");
            var open = new TaskCompletionSource<StorageFile>();
            StorageFile.OpenFromApplicationUri = _ => open.Task;
            try
            {
                fixture.Scene.Background.BlobId = blobId;
                fixture.Presenter.Scene = new SceneSettings();
                open.SetResult(new StorageFile { Path = fixture.GetBlobPath(blobId) });
                fixture.Presenter.Dispatcher.Drain();
                Check(fixture.View.Source == null, "A stale file open showed video.");
            }
            finally
            {
                StorageFile.OpenFromApplicationUri = null;
            }
        });

        run("Suspension defers opening a replacement until resume", () =>
        {
            using var fixture = new Fixture();
            var session = fixture.View.Session!;
            fixture.Application.Suspend();
            Check(!session.IsPlaying, "Suspend left playback running.");
            fixture.Scene.Background.BlobId = fixture.AddVideo("suspended");
            Check(session.IsDisposed && !fixture.View.Session!.IsPlaying, "Replacement played during suspension.");
            fixture.Application.Resume();
            fixture.Presenter.Dispatcher.Drain();
            Check(fixture.View.Session!.IsPlaying, "Replacement was not resumed.");
        });

        run("Concurrent presenters own independent swapchains and players", () =>
        {
            using var fixture = new Fixture();
            fixture.Scene.Background.EnableSound = true;
            var firstWindow = Window.Current;
            var secondWindow = new Window();
            Window.Current = secondWindow;
            var second = new ScenePresenter { Scene = fixture.Scene };
            second.Load();
            var secondView = (VideoView)second.BackgroundLayerElement.Children.Single();

            var secondPlayer = secondView.Session!;

            second.Dispatcher.Drain();
            Check(!secondPlayer.Audible, "A hidden view selected audio on startup.");
            Window.Current = firstWindow;

            var firstPlayer = fixture.View.Session!;

            fixture.Presenter.Dispatcher.Drain();
            Check(firstPlayer.Audible && !secondPlayer.Audible,
                "A hidden view affected the visible view's audio.");
            Check(!ReferenceEquals(firstPlayer, secondPlayer), "Views shared playback.");
            var suspension = fixture.Application.Suspend();
            Check(!firstPlayer.IsPlaying && secondPlayer.IsPlaying && !suspension.SuspendingOperation.Deferral.IsComplete,
                "Cross-view suspension did not wait for the owning dispatcher.");
            Window.Current = secondWindow;
            second.Dispatcher.Drain();
            Check(!secondPlayer.IsPlaying && suspension.SuspendingOperation.Deferral.IsComplete,
                "Cross-view suspension did not pause and complete its deferral.");
            second.Unload();
            Check(secondPlayer.IsDisposed, "The second view did not release playback.");
            fixture.Application.Resume();
            Window.Current = firstWindow;
            fixture.Presenter.Dispatcher.Drain();
            Check(firstPlayer.IsPlaying, "The first view did not resume independently.");
            Check(secondPlayer.IsDisposed && firstPlayer.IsPlaying, "Unloading one view affected another view.");
        });

        run("Closing the owning window without Unloaded deactivates video playback and unsubscribes lifecycle handlers", () =>
        {
            using var fixture = new Fixture();
            var view = fixture.View;

            var player = view.Session!;

            Check(player.IsPlaying && !player.IsDisposed,
                "Video did not start playing before window close.");
            Check(fixture.Application.SuspendingSubscribers == 1 && fixture.Application.ResumingSubscribers == 1,
                "Loaded presenter did not subscribe to application Suspending/Resuming.");
            Check(Window.Current.ClosedSubscribers == 1,
                "Loaded presenter did not subscribe to Window.Closed.");

            Window.Current.Close();

            Check(player.IsDisposed && view.Source == null, "Window.Closed did not release playback.");
            Check(fixture.Application.SuspendingSubscribers == 0 && fixture.Application.ResumingSubscribers == 0,
                "Window.Closed leaked application Suspending/Resuming subscriptions.");
            Check(Window.Current.ClosedSubscribers == 0,
                "Window.Closed leaked the Window.Closed subscription.");

            fixture.Application.Suspend();
            fixture.Application.Resume();
            fixture.Presenter.Dispatcher.Drain();
            Check(view.Session == null,
                "Suspend/Resume after Window.Closed recreated video playback.");

            fixture.Presenter.Unload();
        });

        run("Background suspending and resuming tolerate missing dispatchers, COM failures, and missing deferrals", () =>
        {
            using var syncContext = new CapturingSynchronizationContext();

            // 1. Null Dispatcher during Suspending and Resuming.
            using (var fixture = new Fixture())
            {

                fixture.Presenter.Dispatcher = null!;
                fixture.Application.Suspend();
                fixture.Application.Resume();
                syncContext.Drain();
            }

            // 2. Dispatcher.HasThreadAccess throwing COMException during Suspending.
            using (var fixture = new Fixture())
            {

                fixture.Presenter.Dispatcher.HasThreadAccessException =
                    new COMException("Dispatcher is shutting down.", unchecked((int)0x8001010E));
                fixture.Application.Suspend();
                syncContext.Drain();
            }

            // 3. Cross-thread Suspending with null SuspendingOperation, null deferral, and RunAsync failure.
            using (var fixture = new Fixture())
            {

                var player = fixture.View.Session!;
                var firstWindow = Window.Current;
                var otherWindow = new Window();

                Window.Current = otherWindow;
                fixture.Application.Suspend(new Windows.ApplicationModel.SuspendingEventArgs
                {
                    SuspendingOperation = null!
                });
                Window.Current = firstWindow;
                fixture.Presenter.Dispatcher.Drain();
                syncContext.Drain();
                Check(!player.IsPlaying,
                    "Cross-thread suspend with null SuspendingOperation did not pause playback.");

                fixture.Application.Resume();
                fixture.Presenter.Dispatcher.Drain();
                syncContext.Drain();
                Check(player.IsPlaying,
                    "Resume did not restore playback before null-deferral check.");

                Window.Current = otherWindow;
                fixture.Application.Suspend(new Windows.ApplicationModel.SuspendingEventArgs
                {
                    SuspendingOperation = new Windows.ApplicationModel.SuspendingOperation
                    {
                        ReturnNullDeferral = true
                    }
                });
                Window.Current = firstWindow;
                fixture.Presenter.Dispatcher.Drain();
                syncContext.Drain();
                Check(!player.IsPlaying,
                    "Cross-thread suspend with null deferral did not pause playback.");

                fixture.Application.Resume();
                fixture.Presenter.Dispatcher.Drain();
                syncContext.Drain();

                Window.Current = otherWindow;
                fixture.Presenter.Dispatcher.RunAsyncException =
                    new COMException("RPC server unavailable.", unchecked((int)0x800706BA));
                var failedSuspend = fixture.Application.Suspend();
                Window.Current = firstWindow;
                syncContext.Drain();
                Check(failedSuspend.SuspendingOperation.Deferral.IsComplete,
                    "Failed RunAsync during Suspending leaked the deferral.");
            }
        });
    }

    private sealed class CapturingSynchronizationContext : SynchronizationContext, IDisposable
    {
        private readonly SynchronizationContext? _previous = Current;
        private readonly System.Collections.Concurrent.ConcurrentQueue<(SendOrPostCallback Callback, object? State)> _posts = new();

        public CapturingSynchronizationContext() => SetSynchronizationContext(this);

        public override void Post(SendOrPostCallback d, object? state) => _posts.Enqueue((d, state));

        public void Drain()
        {
            while (_posts.TryDequeue(out var item))
            {
                item.Callback(item.State);
            }
        }

        public void Dispose() => SetSynchronizationContext(_previous);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new Exception(message);
        }
    }

    private sealed class VideoClock : TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;
        public void Advance(TimeSpan duration) => _ticks += duration.Ticks;
    }

    private sealed class BatterySource : ISystemStatusSource
    {
        private Action<SystemStatusSnapshot>? _publish;
        internal bool Watching => _publish != null;

        public IDisposable Watch(SystemStatusKind kind, Action<SystemStatusSnapshot> publish)
        {
            Check(kind == SystemStatusKind.Battery, "Unexpected native observer.");
            _publish = publish;
            SetPower(false);
            return System.Reactive.Disposables.Disposable.Create(() => _publish = null);
        }

        internal void SetPower(bool pluggedIn, SystemStatusAvailability availability = SystemStatusAvailability.Available) =>
            _publish?.Invoke(new SystemStatusSnapshot { Availability = availability, IsPluggedIn = pluggedIn });
    }

    private sealed class Fixture : IDisposable
    {
        internal Application Application { get; } = new();
        internal ScenePresenter Presenter { get; }
        internal SceneSettings Scene { get; }
        internal string VideoPath { get; }
        internal VideoView View => (VideoView)Presenter.BackgroundLayerElement.Children.Single();
        private readonly SceneService _scenes;
        private readonly SceneBlobStorageService _blobs;
        private readonly SettingsService _settings;

        internal SettingsService Settings => _settings;
        internal VideoClock Clock { get; } = new();
        internal BatterySource Battery { get; } = new();
        internal UIElement Input { get; } = new Windows.UI.Xaml.Controls.Grid();

        internal Fixture(bool monitor = false, bool editing = false)
        {
            Window.Current.SetVisible(true);
            var directory = ApplicationData.Current.LocalFolder.Path;
            _settings = new SettingsService(NullLogger<SettingsService>.Instance, Path.Combine(directory, "Settings.json"));
            _settings.LoadSettingsAsync().GetAwaiter().GetResult();
            _scenes = new SceneService(_settings, NullLogger<SceneService>.Instance, directory);
            _scenes.Initialize();
            _blobs = new SceneBlobStorageService(_scenes);
            IAppHost.Host = new HostBuilder().ConfigureLogging(logging => logging.AddDebug())
                .ConfigureServices(services =>
                {
                    services.AddSingleton(_settings);
                    services.AddSingleton<TimeProvider>(Clock);
                    services.AddSingleton<ISystemStatusSource>(Battery);
                    services.AddSingleton<ISystemStatusService, SystemStatusService>();
                    services.AddSingleton<ISceneService>(_scenes);
                    services.AddSingleton<ISceneBlobStorageService>(_blobs);
                    services.AddSingleton<FeatureRegistryService>();
                    services.AddSingleton<IFeatureService, FeatureService>();
                }).Build();
            Scene = new SceneSettings { SceneId = _scenes.ActiveSceneId };
            var blobId = AddVideo("first");
            VideoPath = GetBlobPath(blobId);
            Scene.Background.Mode = BackgroundMode.Video;
            Scene.Background.BlobId = blobId;
            Presenter = new ScenePresenter { Scene = Scene, IsEditing = editing };
            if (monitor)
            {
                Presenter.ParallaxInputSurface = Input;
                Presenter.VideoIdleTimeout = VideoIdlePolicy.Observe();
            }
            Presenter.Load();
        }

        internal string AddVideo(string contents) => AddVideo(Scene.SceneId, contents);

        internal string GetBlobPath(string blobId) =>
            Path.Combine(_scenes.GetSceneDirectory(Scene.SceneId), "Blobs", blobId[..2], blobId);

        private string AddVideo(Guid sceneId, string contents)
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(contents));
            return _blobs.ImportAsync(sceneId, stream).GetAwaiter().GetResult();
        }

        internal SceneSettings CreateVideoScene()
        {
            var scene = _scenes.Create("Second video scene");
            scene.Background.Mode = BackgroundMode.Video;
            scene.Background.BlobId = AddVideo(scene.SceneId, "another scene");
            return scene;
        }

        public void Dispose()
        {
            Presenter.Unload();
            _scenes.Dispose();
            _settings.Dispose();
        }
    }
}
