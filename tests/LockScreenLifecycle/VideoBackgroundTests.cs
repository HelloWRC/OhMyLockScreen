using LibVLCSharp.Platforms.Windows;
using LibVLCSharp.Shared;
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
using VideoView = OhMyLockScreen.Shared.Controls.Scene.BackgroundVideoView;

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
            fixture.View.Initialize("reload");
            var player = fixture.View.MediaPlayer!;
            fixture.Clock.Advance(TimeSpan.FromMinutes(1));
            player.Finish();
            fixture.Presenter.Dispatcher.Drain();
            Check(!player.IsPlaying, "Settings reload lost the one-minute threshold.");
            service.Settings.VideoIdleTimeoutMinutes = 2;
            fixture.Presenter.Dispatcher.Drain();
            Check(player.PlayCalls == 2, "Increasing the timeout did not wake the ended video.");
            fixture.Clock.Advance(TimeSpan.FromMinutes(1));
            player.Finish();
            fixture.Presenter.Dispatcher.Drain();
            Check(!player.IsPlaying, "New timeout not applied.");
            service.Settings.VideoIdlePauseMode = VideoIdlePauseMode.Never;
            fixture.Presenter.Dispatcher.Drain();
            Check(player.PlayCalls == 3 && service.Settings.VideoIdleTimeoutMinutes == 2, "Never lost timeout or kept video idle.");
            fixture.Clock.Advance(TimeSpan.FromHours(1));
            player.Finish();
            fixture.Presenter.Dispatcher.Drain();
            Check(player.PlayCalls == 4, "Never paused the loop.");
        });

        run("Play once retains the frame across activity, power and resume until the next session", () =>
        {
            using var fixture = new Fixture(monitor: true);
            fixture.Scene.Background.PlayOnce = true;
            fixture.Scene.Background.EnableSound = true;
            var view = fixture.View;
            view.Initialize("once");
            var player = view.MediaPlayer!;
            player.DiscoverAudio(7);
            fixture.Presenter.Dispatcher.Drain();
            Check(player.AudioTrack == 7, "First play unexpectedly muted.");
            player.Finish();
            player.Finish();
            fixture.Presenter.Dispatcher.Drain();
            fixture.Input.MovePointer(new Pointer(1, PointerDeviceType.Mouse), default, 1, handled: true);
            fixture.Input.PressKey(VirtualKey.A);
            fixture.Battery.SetPower(pluggedIn: true);
            fixture.Settings.Settings.VideoIdlePauseMode = VideoIdlePauseMode.Never;
            fixture.Application.Suspend();
            fixture.Application.Resume();
            player.DiscoverAudio(9);
            fixture.Presenter.Dispatcher.Drain();
            Check(ReferenceEquals(view, fixture.View) && !player.IsPlaying && player.PlayCalls == 1
                && player.StopCalls == 0 && player.AudioTrack == -1 && !player.IsDisposed,
                "Play once restarted, lost its surface or restored audio.");
            fixture.Presenter.Unload();
            fixture.Presenter.Load();
            fixture.View.Initialize("next");
            Check(fixture.View.MediaPlayer!.IsPlaying && player.IsDisposed, "Next session did not play once again.");
        });

        run("Activity resets the idle deadline, and handled pointer and keyboard input wake the loop", () =>
        {
            using var fixture = new Fixture(monitor: true);
            fixture.View.Initialize("input");
            var player = fixture.View.MediaPlayer!;
            var mouse = new Pointer(1, PointerDeviceType.Mouse);
            var input = fixture.Input;
            var timeout = TimeSpan.FromMinutes(5);
            fixture.Clock.Advance(timeout - TimeSpan.FromTicks(1));
            player.Finish();
            fixture.Presenter.Dispatcher.Drain();
            Check(player.PlayCalls == 2, "Paused before reaching the timeout.");
            fixture.Clock.Advance(TimeSpan.FromSeconds(1));
            Check(player.IsPlaying, "Video was cut off mid-cycle.");
            Check(input.PressKey(VirtualKey.A, handled: true).Handled, "Changed consumed key input.");
            player.Finish();
            fixture.Presenter.Dispatcher.Drain();
            Check(player.PlayCalls == 3, "Activity before the end did not cancel the pause.");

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
                var count = player.PlayCalls;
                fixture.Clock.Advance(timeout);
                player.Finish();
                fixture.Presenter.Dispatcher.Drain();
                Check(!player.IsPlaying && player.PlayCalls == count, "Exactly five minutes did not pause at the end.");
                action();
                fixture.Presenter.Dispatcher.Drain();
                Check(player.IsPlaying && player.PlayCalls == count + 1, "Input did not restart exactly once.");
            }
        });

        run("Battery mode honors availability and external power, and releases subscriptions", () =>
        {
            using var fixture = new Fixture(monitor: true);
            fixture.View.Initialize("battery");
            var player = fixture.View.MediaPlayer!;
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
            Check(player.IsPlaying && player.PlayCalls == 5, "Connecting power did not restart the loop.");
            fixture.Presenter.Unload();
            Check(!fixture.Battery.Watching && fixture.Input.HandledInputSubscribers == 0, "Unloaded video retained listeners.");
        });

        run("Video replacement and scene switches reset idle time", () =>
        {
            using var fixture = new Fixture(monitor: true);
            fixture.View.Initialize("old");
            fixture.Clock.Advance(TimeSpan.FromMinutes(6));
            fixture.Scene.Background.BlobId = fixture.AddVideo("new");
            fixture.View.Initialize("new");
            var player = fixture.View.MediaPlayer!;
            player.Finish();
            fixture.Presenter.Dispatcher.Drain();
            Check(player.IsPlaying, "Replacement inherited the old idle timeout.");
            fixture.Clock.Advance(TimeSpan.FromMinutes(6));
            player.Finish();
            fixture.Presenter.Dispatcher.Drain();
            Check(!player.IsPlaying, "Replacement did not monitor activity.");
            fixture.Presenter.Scene = fixture.CreateVideoScene();
            fixture.View.Initialize("new scene");
            var next = fixture.View.MediaPlayer!;
            next.Finish();
            fixture.Presenter.Dispatcher.Drain();
            Check(next.IsPlaying && player.IsDisposed, "Scene switch retained the old pause state.");
            _ = fixture.Presenter.PlayUnlockAnimationAsync();
            Check(!fixture.Battery.Watching, "Dismissing view retained battery monitoring.");
        });

        run("Editor honors play once, reframes the held image and resumes looping without idle pause", () =>
        {
            using var editor = new Fixture(monitor: true, editing: true);
            editor.Presenter.BackgroundLayerElement.Resize(800, 600);
            editor.View.Initialize("editor");
            var preview = editor.View.MediaPlayer!;
            var panel = (Windows.UI.Xaml.Controls.SwapChainPanel)editor.View.Children.Single();
            var chain = editor.View.GetSwapChain()!;
            panel.Resize(800, 600);
            preview.Media!.Tracks = [new MediaTrack(TrackType.Video, 1, new(new VideoTrack(1920, 1080)))];
            preview.OutputVideo();
            editor.Presenter.Dispatcher.Drain();
            editor.Scene.Background.PlayOnce = true;
            Check(preview.CropGeometry == string.Empty && chain.FullFrame == (1920, 1080),
                "Play once discarded the sides of the original video in a 4:3 viewport.");
            preview.Finish();
            editor.Presenter.Dispatcher.Drain();
            var updates = chain.UpdateSizeCalls;
            foreach (var (w, h) in new[] { (640, 360), (1080, 1920), (2560, 1080), (3840, 2160) })
            {
                editor.Presenter.BackgroundLayerElement.Resize(w, h);
                panel.Resize(w, h);
                Check(!preview.IsPlaying && preview.PlayCalls == 1 && preview.StopCalls == 0
                    && chain.HeldViewport == (w, h) && chain.UpdateSizeCalls == updates,
                    "Editor resize restarted the player or resized the held buffer.");
            }

            editor.Scene.Background.PlayOnce = false;
            Check(preview.IsPlaying && preview.PlayCalls == 2 && chain.HeldViewport == null
                && chain.FullFrame == null && preview.CropAtPlay == "3840:2160", "Toggling off did not restore live layout.");
            editor.Clock.Advance(TimeSpan.FromHours(1));
            preview.Finish();
            editor.Presenter.Dispatcher.Drain();
            Check(preview.IsPlaying && preview.PlayCalls == 3 && !editor.Battery.Watching, "Editor applied idle pause.");
        });

        run("Idle hold follows layout and DPI without losing the rotated full frame", () =>
        {
            using var fixture = new Fixture(monitor: true);
            fixture.View.Initialize("idle-resize");
            var player = fixture.View.MediaPlayer!;
            var rotated = new VideoTrack(720, 576, 16, 15, VideoOrientation.RightTop);
            player.Media!.Tracks = [new MediaTrack(TrackType.Video, 1, new(rotated))];
            player.OutputVideo();
            fixture.Presenter.Dispatcher.Drain();
            var chain = fixture.View.GetSwapChain()!;
            Check(chain.FullFrame == (576, 768), "Rotation or non-square video pixels were ignored.");
            fixture.Clock.Advance(TimeSpan.FromMinutes(5));
            player.Finish();
            fixture.Presenter.Dispatcher.Drain();
            var panel = (Windows.UI.Xaml.Controls.SwapChainPanel)fixture.View.Children.Single();
            panel.Resize(480, 640);
            Windows.Graphics.Display.DisplayInformation.Current.SetScale(1.5);
            Check(chain.HeldViewport == (480, 640) && !player.IsPlaying, "DPI or size changes disturbed the idle hold.");
            fixture.Input.PressKey(VirtualKey.A, handled: true);
            Check(chain.HeldViewport == null && player.IsPlaying && player.PlayCalls == 2, "Idle wake kept the frozen layout.");
        });

        run("Repeated video toggles and scene switches release players before detaching and disposing GPU resources", () =>
        {
            using var fixture = new Fixture();
            var secondScene = fixture.CreateVideoScene();
            for (var cycle = 0; cycle < 30; cycle++)
            {
                fixture.Presenter.Scene = fixture.Scene;
                fixture.Scene.Background.Mode = BackgroundMode.Video;
                fixture.View.Initialize("toggle");
                var view = fixture.View;
                var player = view.MediaPlayer!;
                var chain = view.GetSwapChain()!;
                chain.BeforeDispose = () => Check(player.IsDisposed && player.LibVlc.IsDisposed && player.Subscribers == 0,
                    "GPU resources were released before VLC stopped using them.");
                player.Finish();
                fixture.Scene.Background.Mode = BackgroundMode.None;
                view.Load();
                view.Resize(2560, 1440);
                Check(chain.IsDisposed && view.GetSwapChain() == null, "Disabling video retained GPU resources.");

                fixture.Scene.Background.Mode = BackgroundMode.Video;
                fixture.View.Initialize("scene-one");
                var previous = fixture.View.GetSwapChain()!;
                fixture.Presenter.Scene = secondScene;
                fixture.View.Initialize("scene-two");
                fixture.Presenter.Dispatcher.Drain();
                Check(previous.IsDisposed, "Switching scenes retained the old swapchain.");
                Check(VideoSwapChain.Created.Count(resource => !resource.IsDisposed) == 1,
                    "Repeated toggles and switches accumulated GPU resources.");
            }

            fixture.Presenter.Unload();
            Check(VideoSwapChain.Created.All(resource => resource.IsDisposed && !resource.IsAttached),
                "Unloading retained a video surface.");
        });

        run("A video surface unloading first stops VLC before destroying its swapchain and can reload", () =>
        {
            using var fixture = new Fixture();
            var view = fixture.View;
            view.Initialize("child-unload");
            var player = view.MediaPlayer!;
            var chain = view.GetSwapChain()!;
            chain.BeforeDispose = () => Check(player.IsDisposed && player.LibVlc.IsDisposed,
                "Child Unloaded destroyed pointers still used by VLC.");
            view.Unload();
            fixture.Application.Resume();
            fixture.Presenter.Dispatcher.Drain();
            Check(chain.IsDisposed && view.MediaPlayer == null, "Resume reused a destroyed swapchain.");
            view.Load();
            Check(view.MediaPlayer is { IsPlaying: true, IsDisposed: false }
                && !ReferenceEquals(chain, view.GetSwapChain()), "Reload did not create a new rendering lifetime.");
        });

        run("Video surface initialization failure removes the surface and reports once", () =>
        {
            using var fixture = new Fixture();
            var failures = 0;
            fixture.Presenter.BackgroundFailed += (_, _) => failures++;
            var view = fixture.View;
            VideoSwapChain.FailOnCreate = true;
            view.Initialize("failed-device");
            view.Load();
            Check(failures == 1 && view.GetSwapChain() == null
                && fixture.Presenter.BackgroundLayerElement.Children.Count == 0,
                "A failed D3D initialization retained a surface or kept its event handlers.");
        });

        run("Editor viewport changes clip a fixed video surface without changing its crop or restarting playback", () =>
        {
            using var fixture = new Fixture();
            var presenter = fixture.Presenter;
            presenter.BackgroundViewportSize = new Size(1920, 1080);
            presenter.BackgroundLayerElement.Resize(1920, 1080);
            fixture.View.Initialize("fixed-editor-viewport");
            var player = fixture.View.MediaPlayer!;
            var view = fixture.View;

            foreach (var width in new[] { 1920d, 1763.25, 1401.75, 1238, 1579.5, 1920 })
            {
                presenter.BackgroundViewportElement.Resize(width, 1080);
                var layer = presenter.BackgroundLayerElement;
                Check(layer.Width == 1920 && layer.Height == 1080 && layer.HorizontalAlignment == HorizontalAlignment.Center
                    && layer.VerticalAlignment == VerticalAlignment.Center, "Animating the editor viewport changed the video surface dimensions or alignment.");
                Check(presenter.BackgroundViewportElement.Clip!.Rect == new Rect(0, 0, width, 1080),
                    "Video clipping did not follow the editor viewport.");
                Check(ReferenceEquals(view, fixture.View) && player.PlayCalls == 1 && player.CropGeometry == "1920:1080",
                    "Animating the viewport restarted playback or changed native cropping.");
            }

            presenter.BackgroundViewportSize = new Size(1600, 900);
            presenter.BackgroundLayerElement.Resize(1600, 900);
            Check(player.CropGeometry == "1600:900" && player.PlayCalls == 1, "A real window resize did not update cropping without restarting playback.");
            presenter.BackgroundViewportSize = default;
            Check(double.IsNaN(presenter.BackgroundLayerElement.Width) && double.IsNaN(presenter.BackgroundLayerElement.Height)
                && presenter.BackgroundLayerElement.HorizontalAlignment == HorizontalAlignment.Stretch
                && presenter.BackgroundLayerElement.VerticalAlignment == VerticalAlignment.Stretch,
                "Clearing the fixed editor size did not restore the default scene layout.");
        });

        run("Video waits for its own swapchain and preserves path, mute and crop settings", () =>
        {
            using var fixture = new Fixture();
            var presenter = fixture.Presenter;
            var view = fixture.View;
            Check(view.MediaPlayer == null, "Playback started before the swapchain was initialized.");
            Check(!view.IsHitTestVisible, "The background intercepted input.");
            view.Initialize("--winrt-swapchain=first", "--winrt-d3dcontext=first");
            var player = view.MediaPlayer!;
            Check(player.LibVlc.Options.SequenceEqual(["--winrt-swapchain=first", "--winrt-d3dcontext=first"]),
                "The player did not use its view's swapchain.");
            Check(player.Media!.Source == fixture.VideoPath && player.Media.Type == FromType.FromPath,
                "Local paths containing spaces, Chinese and URI characters were changed.");
            player.DiscoverAudio(7);
            Check(player.AudioTrack == -1 && player.IsPlaying, "Audio started before the first UI callback.");

            presenter.BackgroundLayerElement.Resize(1920, 1080);
            player.OutputVideo();
            presenter.Dispatcher.Drain();
            Check(player.AudioTrack == -1, "A muted background selected an audio track.");
            Check(player.CropGeometry == "1920:1080", "Video did not crop to the viewport aspect ratio.");
            presenter.BackgroundLayerElement.Resize(1080, 1920);
            Check(player.CropGeometry == "1080:1920", "Resizing did not update crop geometry.");
            fixture.Scene.Background.EnableSound = true;
            Check(player.AudioTrack == 7 && player.PlayCalls == 1, "Enabling sound did not select the actual track in place.");
            fixture.Scene.Background.EnableSound = false;
            Check(player.AudioTrack == -1 && player.PlayCalls == 1, "Disabling sound did not deselect the track in place.");
            presenter.Load();
            Check(ReferenceEquals(view, fixture.View) && player.PlayCalls == 1, "Repeated Loaded restarted playback.");
        });

        run("Audio discovery respects the latest setting, window visibility and dismissal", () =>
        {
            using var fixture = new Fixture();
            fixture.Scene.Background.EnableSound = true;
            fixture.View.Initialize("audio");
            var player = fixture.View.MediaPlayer!;
            player.DiscoverAudio(3);
            fixture.Scene.Background.EnableSound = false;
            fixture.Presenter.Dispatcher.Drain();
            Check(player.AudioTrack == -1, "A queued audio callback overrode the current setting.");

            Window.Current.SetVisible(false);
            fixture.Scene.Background.EnableSound = true;
            Check(player.AudioTrack == -1, "A hidden window started playing sound.");
            Window.Current.SetVisible(true);
            Check(player.AudioTrack == 3, "A visible window did not recover enabled audio.");
            Window.Current.SetVisible(false);
            Check(player.AudioTrack == -1, "A hidden window kept playing sound.");
            Window.Current.SetVisible(true);
            _ = fixture.Presenter.PlayUnlockAnimationAsync();
            Check(player.AudioTrack == -1, "Dismissing the scene left audio playing.");
            player.DiscoverAudio(5);
            fixture.Presenter.Dispatcher.Drain();
            Check(player.AudioTrack == -1 && player.PlayCalls == 1, "Late discovery restored dismissed audio.");
            fixture.Presenter.Unload();
            Check(Window.Current.VisibilitySubscribers == 0, "The unloaded player retained its window.");
        });

        run("Video restarts after every end and sets fill cropping before the next frame", () =>
        {
            using var fixture = new Fixture();
            var presenter = fixture.Presenter;
            presenter.BackgroundLayerElement.Resize(1920, 1200);
            var view = fixture.View;
            view.Initialize("loop");
            var player = view.MediaPlayer!;
            var media = player.Media;
            Check(player.CropAtPlay == "1920:1200", "Initial playback started before fill cropping was set.");
            fixture.Scene.Background.EnableSound = true;

            for (var cycle = 1; cycle <= 3; cycle++)
            {
                presenter.BackgroundLayerElement.Resize(1920 + cycle, 1200);
                player.CropGeometry = null;
                player.Finish();
                player.Finish();
                Check(!player.IsPlaying && player.PlayCalls == cycle && player.StopCalls == cycle - 1,
                    "An end callback synchronously stopped or restarted native playback.");
                presenter.Dispatcher.Drain();
                Check(player.IsPlaying && player.PlayCalls == cycle + 1 && player.StopCalls == cycle,
                    "An end did not restart playback exactly once.");
                player.DiscoverAudio(cycle);
                presenter.Dispatcher.Drain();
                Check(player.CropAtPlay == $"{1920 + cycle}:1200" && player.AudioTrack == cycle,
                    "Loop playback lost fill cropping or the current sound setting.");
                Check(ReferenceEquals(player.Media, media) && ReferenceEquals(view, fixture.View)
                    && !player.LibVlc.IsDisposed, "Looping unnecessarily replaced the media or rendering resources.");

                player.CropGeometry = null;
                player.OutputVideo();
                presenter.Dispatcher.Drain();
                Check(player.CropGeometry == $"{1920 + cycle}:1200", "A new video output did not restore fill cropping.");
            }
        });

        run("Video output destruction and stale output callbacks do not change cropping", () =>
        {
            using var fixture = new Fixture();
            fixture.Presenter.BackgroundLayerElement.Resize(1600, 1000);
            fixture.View.Initialize("output");
            var player = fixture.View.MediaPlayer!;
            player.OutputVideo();
            player.OutputVideo(0);
            player.CropGeometry = null;
            fixture.Presenter.Dispatcher.Drain();
            Check(player.CropGeometry == null, "Crop was written after video output had been destroyed.");
            player.OutputVideo();
            fixture.Presenter.Dispatcher.Drain();
            Check(player.CropGeometry == "1600:1000", "A valid replacement output did not get fill cropping.");
        });

        run("A video ending during suspension restarts only after its view resumes", () =>
        {
            using var fixture = new Fixture();
            fixture.View.Initialize("suspended-end");
            var player = fixture.View.MediaPlayer!;
            player.Finish();
            fixture.Application.Suspend();
            fixture.Presenter.Dispatcher.Drain();
            Check(!player.IsPlaying && player.StopCalls == 0 && player.PlayCalls == 1,
                "An ended video restarted while suspended.");
            fixture.Application.Resume();
            fixture.Presenter.Dispatcher.Drain();
            Check(player.IsPlaying && player.StopCalls == 1 && player.PlayCalls == 2,
                "Resume unpaused an ended input instead of restarting it.");
        });

        run("Queued end callbacks cannot restart replaced, disabled or reloaded backgrounds", () =>
        {
            using var fixture = new Fixture();
            fixture.View.Initialize("old");
            var first = fixture.View.MediaPlayer!;
            first.Finish();
            fixture.Scene.Background.BlobId = fixture.AddVideo("replacement");
            fixture.View.Initialize("replacement");
            var second = fixture.View.MediaPlayer!;
            fixture.Presenter.Dispatcher.Drain();
            Check(first.IsDisposed && first.PlayCalls == 1 && second.PlayCalls == 1,
                "A replaced player's end callback restarted playback.");
            second.Finish();
            fixture.Scene.Background.Mode = BackgroundMode.None;
            fixture.Presenter.Dispatcher.Drain();
            Check(second.IsDisposed && second.PlayCalls == 1
                && fixture.Presenter.BackgroundLayerElement.Children.Count == 0,
                "Disabling the background did not cancel queued looping.");
            fixture.Scene.Background.Mode = BackgroundMode.Video;
            fixture.View.Initialize("before-unload");
            var third = fixture.View.MediaPlayer!;
            third.Finish();
            fixture.Presenter.Unload();
            fixture.Presenter.Load();
            fixture.View.Initialize("reloaded");
            var fourth = fixture.View.MediaPlayer!;
            fixture.Presenter.Dispatcher.Drain();
            Check(third.IsDisposed && third.PlayCalls == 1 && fourth.PlayCalls == 1 && fourth.IsPlaying,
                "An earlier view lifetime restarted the reloaded background.");
        });

        run("Loop restart failure reports once and releases the current player", () =>
        {
            using var fixture = new Fixture();
            fixture.View.Initialize("restart-failure");
            var player = fixture.View.MediaPlayer!;
            var failures = 0;
            fixture.Presenter.BackgroundFailed += (_, message) =>
            {
                Check(message.StartsWith("无法播放背景视频："), "Restart failure lost its diagnostic prefix.");
                failures++;
            };
            MediaPlayer.FailOnPlay = true;
            player.Finish();
            player.Finish();
            fixture.Presenter.Dispatcher.Drain();
            Check(failures == 1 && player.IsDisposed && player.LibVlc.IsDisposed && player.Subscribers == 0,
                "Failed looping did not report once and release subscriptions and native resources.");
        });

        run("Video settings and scene replacements release old players and detach old models", () =>
        {
            using var fixture = new Fixture();
            var oldView = fixture.View;
            oldView.Initialize("first");
            var first = oldView.MediaPlayer!;
            first.DiscoverAudio(3);
            var oldBackground = fixture.Scene.Background;
            var firstBlob = fixture.Scene.Background.BlobId;
            var secondBlob = fixture.AddVideo("second");
            fixture.Scene.Background = new BackgroundSettings
            {
                Mode = BackgroundMode.Video,
                BlobId = secondBlob,
                EnableSound = true
            };
            Check(first.IsDisposed && first.LibVlc.IsDisposed && first.StopCalls == 1 && first.Subscribers == 0,
                "Replacing settings did not release the old player and libvlc.");
            var secondView = fixture.View;
            oldView.Initialize("stale");
            oldBackground.BlobId = new string('a', 64);
            Check(ReferenceEquals(secondView, fixture.View), "An old model or swapchain changed the new video.");
            secondView.Initialize("second");
            var second = secondView.MediaPlayer!;
            second.DiscoverAudio(9);
            fixture.Presenter.Dispatcher.Drain();
            Check(second.Media!.Source == fixture.GetBlobPath(secondBlob) && second.AudioTrack == 9,
                "Replacement settings were not applied.");

            fixture.Scene.Background.BlobId = firstBlob;
            Check(second.IsDisposed && !ReferenceEquals(secondView, fixture.View), "Changing source kept the old player.");
            var thirdView = fixture.View;
            thirdView.Initialize("third");
            var third = thirdView.MediaPlayer!;
            fixture.Presenter.Scene = new SceneSettings();
            Check(third.IsDisposed && fixture.Presenter.BackgroundLayerElement.Visibility == Visibility.Collapsed,
                "Switching to a scene without video did not stop playback.");
            fixture.Scene.Background.BlobId = secondBlob;
            Check(fixture.Presenter.BackgroundLayerElement.Children.Count == 0, "An old scene remained subscribed.");
        });

        run("Queued native errors cannot stop a replacement video or an unloaded presenter", () =>
        {
            using var fixture = new Fixture();
            var presenter = fixture.Presenter;
            var firstView = fixture.View;
            firstView.Initialize("first");
            firstView.MediaPlayer!.Fail();
            fixture.Scene.Background.BlobId = fixture.AddVideo("second");
            var secondView = fixture.View;
            secondView.Initialize("second");
            var second = secondView.MediaPlayer!;
            string? failure = null;
            presenter.BackgroundFailed += (_, message) => failure = message;
            presenter.Dispatcher.Drain();
            Check(failure == null && !second.IsDisposed, "A queued old error stopped the replacement video.");
            second.Fail();
            presenter.Unload();
            presenter.Dispatcher.Drain();
            Check(failure == null && second.IsDisposed, "An unloaded view handled an old playback error.");
            presenter.Load();
            var reloadedView = fixture.View;
            Check(!ReferenceEquals(secondView, reloadedView), "Reload reused a destroyed swapchain.");
            reloadedView.Initialize("reloaded");
            Check(reloadedView.MediaPlayer!.IsPlaying, "Reload did not resume a fresh player.");
        });

        run("Current native errors and synchronous startup failure report once and release playback", () =>
        {
            using var fixture = new Fixture();
            string? failure = null;
            var failures = 0;
            fixture.Presenter.BackgroundFailed += (_, message) => { failure = message; failures++; };
            var view = fixture.View;
            view.Initialize("first");
            var player = view.MediaPlayer!;
            player.Fail();
            player.Fail();
            Check(failure == null, "A native callback changed the UI synchronously.");
            fixture.Presenter.Dispatcher.Drain();
            Check(failures == 1 && failure!.StartsWith("无法播放背景视频：") && player.IsDisposed,
                "Playback errors were not reported once or did not release the player.");

            MediaPlayer.FailOnPlay = true;
            fixture.Scene.Background.EnableSound = true;
            var failedView = fixture.View;
            failedView.Initialize("failed");
            Check(failures == 2 && failedView.MediaPlayer == null
                && fixture.Presenter.BackgroundLayerElement.Children.Count == 0,
                "Synchronous playback failure left a video or failed to report.");
        });

        foreach (var source in new[] { "../outside.mp4", new string('a', 64) })
        {
            run($"Video rejects invalid background source {source}", () =>
            {
                using var fixture = new Fixture();
                fixture.View.Initialize("first");
                var player = fixture.View.MediaPlayer!;
                string? failure = null;
                fixture.Presenter.BackgroundFailed += (_, message) => failure = message;
                fixture.Scene.Background.BlobId = source;
                Check(failure?.StartsWith("无法加载背景视频：") == true && player.IsDisposed
                    && fixture.Presenter.BackgroundLayerElement.Children.Count == 0,
                    "Invalid source did not report an error and release previous playback.");
            });
        }

        run("Disabling video, clearing source and clearing the scene remove playback", () =>
        {
            using var fixture = new Fixture();
            fixture.View.Initialize("first");
            var first = fixture.View.MediaPlayer!;
            fixture.Scene.Background.Mode = BackgroundMode.None;
            Check(first.IsDisposed && fixture.Presenter.BackgroundLayerElement.Children.Count == 0,
                "Disabling video kept playback alive.");
            fixture.Scene.Background.Mode = BackgroundMode.Video;
            fixture.View.Initialize("second");
            var second = fixture.View.MediaPlayer!;
            fixture.Scene.Background.BlobId = null;
            Check(second.IsDisposed && fixture.Presenter.BackgroundLayerElement.Children.Count == 0,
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
                view.Initialize("parallax");
                var player = view.MediaPlayer!;
                fixture.Scene.Background.ParallaxStrength = 0;
                Check(opens == 1 && ReferenceEquals(fixture.View, view) && ReferenceEquals(view.MediaPlayer, player)
                    && player.IsPlaying && player.PlayCalls == 1,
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
                Check(fixture.Presenter.BackgroundLayerElement.Children.Count == 0, "A stale file open showed video.");
            }
            finally
            {
                StorageFile.OpenFromApplicationUri = null;
            }
        });

        run("Suspension pauses and resumes only current playback, including deferred initialization", () =>
        {
            using var fixture = new Fixture();
            fixture.Application.Suspend();
            fixture.View.Initialize("deferred");
            Check(fixture.View.MediaPlayer == null, "Video started while suspended.");
            fixture.Application.Resume();
            fixture.Presenter.Dispatcher.Drain();
            var player = fixture.View.MediaPlayer!;
            Check(player.IsPlaying, "Deferred initialization did not start on resume.");
            fixture.Application.Suspend();
            Check(!player.IsPlaying, "Suspension did not pause the video.");
            fixture.Application.Resume();
            fixture.Presenter.Dispatcher.Drain();
            Check(player.IsPlaying && player.PlayCalls == 1, "Resume restarted rather than unpaused the video.");
            player.SetPause(true);
            fixture.Application.Suspend();
            fixture.Application.Resume();
            fixture.Presenter.Dispatcher.Drain();
            Check(!player.IsPlaying, "Resume started a video that was already paused.");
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
            secondView.Initialize("two");
            var secondPlayer = secondView.MediaPlayer!;
            secondPlayer.DiscoverAudio(2);
            second.Dispatcher.Drain();
            Check(secondPlayer.AudioTrack == -1, "A hidden view selected audio on startup.");
            Window.Current = firstWindow;
            fixture.View.Initialize("one");
            var firstPlayer = fixture.View.MediaPlayer!;
            firstPlayer.DiscoverAudio(1);
            fixture.Presenter.Dispatcher.Drain();
            Check(firstPlayer.AudioTrack == 1 && secondPlayer.AudioTrack == -1,
                "A hidden view affected the visible view's audio.");
            Check(!ReferenceEquals(firstPlayer.LibVlc, secondPlayer.LibVlc), "Views shared libvlc render targets.");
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

        run("Video swapchain metrics preserve normal scales and clamp oversized zoomed canvases", () =>
        {
            var normal = VideoView.ComputeSwapChainMetrics(1920, 1080, 1.0, 1.0);
            Check(normal == (1920, 1080, 1.0, 1.0),
                "Normal 1080p swapchain metrics changed unexpectedly.");

            var highDpi = VideoView.ComputeSwapChainMetrics(1920, 1080, 1.5, 1.5);
            Check(highDpi == (2880, 1620, 1.5, 1.5),
                "High-DPI 1080p swapchain metrics did not match.");

            var clamped = VideoView.ComputeSwapChainMetrics(5120, 1440, 7.5, 7.5);
            Check(clamped.Width == VideoView.MaxSwapChainDimension
                && clamped.Height == 1152
                && Math.Abs(clamped.Width / clamped.ScaleX - 5120) < 1e-6
                && Math.Abs(clamped.Height / clamped.ScaleY - 1440) < 1e-6,
                "Oversized zoomed swapchain was not clamped to 4096 while preserving full DIP coverage.");

            var clampedPortrait = VideoView.ComputeSwapChainMetrics(1440, 5120, 5.0, 5.0);
            Check(clampedPortrait.Height == VideoView.MaxSwapChainDimension
                && clampedPortrait.Width == 1152
                && Math.Abs(clampedPortrait.Width / clampedPortrait.ScaleX - 1440) < 1e-6
                && Math.Abs(clampedPortrait.Height / clampedPortrait.ScaleY - 5120) < 1e-6,
                "Oversized portrait zoomed swapchain was not clamped cleanly.");

            var fractional = VideoView.ComputeSwapChainMetrics(1366, 768, 1.25, 1.25);
            Check(fractional.Width == 1708
                && fractional.Height == 960
                && Math.Abs(fractional.Width / fractional.ScaleX - 1366) < 1e-6
                && Math.Abs(fractional.Height / fractional.ScaleY - 768) < 1e-6,
                "Fractional DPI swapchain metrics did not preserve exact DIP coverage.");
        });

        run("Canvas zoom CompositionScale changes leave video swapchains stable while real DPI and layout resizes update", () =>
        {
            using var fixture = new Fixture();
            var view = fixture.View;
            view.Initialize("zoom-stable");
            var panel = (Windows.UI.Xaml.Controls.SwapChainPanel)view.Children.Single();
            var chain = view.GetSwapChain()!;

            foreach (var scale in new[] { 0.47, 0.85, 1.2, 2.0, 5.0, 0.1 })
            {
                panel.CompositionScaleX = scale;
                panel.CompositionScaleY = scale;
                panel.ChangeScale();
            }

            Check(chain.UpdateSizeCalls == 0 && chain.Size == (1920, 1080, 1.0, 1.0),
                "Canvas zoom CompositionScale notifications triggered swapchain resizes.");

            Windows.Graphics.Display.DisplayInformation.Current.SetScale(1.5);
            Check(chain.UpdateSizeCalls == 1 && chain.Size == (2880, 1620, 1.5, 1.5),
                "Display DPI change did not resize the video swapchain.");

            Windows.Graphics.Display.DisplayInformation.Current.SetScale(1.5);
            Check(chain.UpdateSizeCalls == 1,
                "Repeated identical DPI notification unnecessarily updated the video swapchain.");

            panel.Resize(2560, 1440);
            Check(chain.UpdateSizeCalls == 2 && chain.Size == (3840, 2160, 1.5, 1.5),
                "Layout resize did not update the video swapchain at current display DPI.");

            panel.Resize(2560, 1440);
            Check(chain.UpdateSizeCalls == 2,
                "Repeated identical layout size unnecessarily updated the video swapchain.");

            Check(Windows.Graphics.Display.DisplayInformation.Current.SubscriberCount == 1,
                "Loaded video view did not subscribe to DisplayInformation.DpiChanged.");
            view.Unload();
            Check(Windows.Graphics.Display.DisplayInformation.Current.SubscriberCount == 0,
                "Unloaded video view leaked its DisplayInformation.DpiChanged subscription.");
            view.Load();
            Check(Windows.Graphics.Display.DisplayInformation.Current.SubscriberCount == 1,
                "Reloaded video view did not re-subscribe to DisplayInformation.DpiChanged.");

            fixture.Scene.Background.Mode = BackgroundMode.None;
            Windows.Graphics.Display.DisplayInformation.FailGetForCurrentView = true;
            try
            {
                fixture.Scene.Background.Mode = BackgroundMode.Video;
                var fallbackView = fixture.View;
                fallbackView.Initialize("dpi-fallback");
                Check(fallbackView.GetSwapChain() is { Size: (1920, 1080, 1.0, 1.0) },
                    "Video swapchain failed to fall back to 1.0 scale when DisplayInformation was unavailable.");
            }
            finally
            {
                Windows.Graphics.Display.DisplayInformation.FailGetForCurrentView = false;
            }
        });

        run("Closing the owning window without Unloaded deactivates video playback and unsubscribes lifecycle handlers", () =>
        {
            using var fixture = new Fixture();
            var view = fixture.View;
            view.Initialize("window-close");
            var player = view.MediaPlayer!;
            var chain = view.GetSwapChain()!;

            Check(player.IsPlaying && !player.IsDisposed,
                "Video did not start playing before window close.");
            Check(fixture.Application.SuspendingSubscribers == 1 && fixture.Application.ResumingSubscribers == 1,
                "Loaded presenter did not subscribe to application Suspending/Resuming.");
            Check(Window.Current.ClosedSubscribers == 1,
                "Loaded presenter did not subscribe to Window.Closed.");

            Window.Current.Close();

            Check(player.IsDisposed && player.LibVlc.IsDisposed,
                "Window.Closed did not release the active VLC player.");
            Check(chain.IsDisposed && view.GetSwapChain() == null,
                "Window.Closed did not dispose the video swapchain.");
            Check(fixture.Application.SuspendingSubscribers == 0 && fixture.Application.ResumingSubscribers == 0,
                "Window.Closed leaked application Suspending/Resuming subscriptions.");
            Check(Window.Current.ClosedSubscribers == 0,
                "Window.Closed leaked the Window.Closed subscription.");

            fixture.Application.Suspend();
            fixture.Application.Resume();
            fixture.Presenter.Dispatcher.Drain();
            Check(view.MediaPlayer == null && view.GetSwapChain() == null,
                "Suspend/Resume after Window.Closed recreated video playback.");

            fixture.Presenter.Unload();
        });

        run("Background suspending and resuming tolerate missing dispatchers, COM failures, and missing deferrals", () =>
        {
            using var syncContext = new CapturingSynchronizationContext();

            // 1. Null Dispatcher during Suspending and Resuming.
            using (var fixture = new Fixture())
            {
                fixture.View.Initialize("null-dispatcher");
                fixture.Presenter.Dispatcher = null!;
                fixture.Application.Suspend();
                fixture.Application.Resume();
                syncContext.Drain();
            }

            // 2. Dispatcher.HasThreadAccess throwing COMException during Suspending.
            using (var fixture = new Fixture())
            {
                fixture.View.Initialize("com-exception-dispatcher");
                fixture.Presenter.Dispatcher.HasThreadAccessException =
                    new COMException("Dispatcher is shutting down.", unchecked((int)0x8001010E));
                fixture.Application.Suspend();
                syncContext.Drain();
            }

            // 3. Cross-thread Suspending with null SuspendingOperation, null deferral, and RunAsync failure.
            using (var fixture = new Fixture())
            {
                fixture.View.Initialize("cross-thread-guards");
                var player = fixture.View.MediaPlayer!;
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
