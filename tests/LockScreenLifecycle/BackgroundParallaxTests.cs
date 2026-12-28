using System.Numerics;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OhMyLockScreen;
using OhMyLockScreen.Core.Helpers.Serialization;
using OhMyLockScreen.Services;
using OhMyLockScreen.Services.FeatureHost;
using OhMyLockScreen.Services.Sensors;
using OhMyLockScreen.Core;
using OhMyLockScreen.Shared.Abstractions.Services.FeatureHost;
using OhMyLockScreen.Shared.Abstractions.Services.Sensors;
using OhMyLockScreen.Shared.Controls.Scene;
using OhMyLockScreen.Shared.Models.Scene;
using OhMyLockScreen.Shared.Models.Sensors;
using OhMyLockScreen.Shared.Services.FeatureHost;
using OhMyLockScreen.Views;
using Windows.Devices.Input;
using Windows.System.UserProfile;
using Windows.UI.Composition;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Hosting;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media.Animation;

internal static class BackgroundParallaxTests
{
    private static readonly TimeSpan OldParallaxTickInterval = TimeSpan.FromMilliseconds(1000d / 60);

    private static int ParallaxTimersCreated => DispatcherTimer.Created.Count(timer =>
        timer.Interval == OldParallaxTickInterval);

    private static Visual GetParallaxVisual(ScenePresenter presenter) =>
        ElementCompositionPreview.GetElementVisual(presenter.BackgroundParallaxHostElement);

    internal static void Run(Action<string, Action> run)
    {
        run("None background mode suppresses only editor and preview parallax without changing scene strength", () =>
        {
            StartPresenterHost();
            var scene = new SceneSettings { Background = new BackgroundSettings { ParallaxStrength = 200 } };
            var editor = new ScenePresenter { Scene = scene, IsEditing = true, SuppressParallaxWithoutBackground = true };
            var lockView = new ScenePresenter { Scene = scene };
            var mouse = new Pointer(1, PointerDeviceType.Mouse);
            editor.BackgroundViewportElement.Resize(1024, 768);
            lockView.BackgroundViewportElement.Resize(1024, 768);
            editor.Load();
            lockView.Load();
            try
            {
                void CheckEditorIsStationary()
                {
                    var visual = GetParallaxVisual(editor);
                    var scale = visual.EvaluateScale();
                    var translation = visual.EvaluateTranslation();
                    Check(Math.Abs(scale.X - 1f) < 0.00001
                        && Math.Abs(scale.Y - 1f) < 0.00001
                        && translation == Vector3.Zero
                        && ParallaxTimersCreated == 0,
                        "None mode left a transform or timer active in the editor presenter.");
                }

                editor.SceneRootElement.MovePointer(mouse, new(1024, 0), 0);
                lockView.SceneRootElement.MovePointer(mouse, new(1024, 0), 0);
                SettleAt(0);
                CheckEditorIsStationary();
                CheckNear(GetParallaxVisual(lockView).EvaluateTranslation().X, 8.209566,
                    "The editor policy also disabled parallax on the lock view.");

                editor.IsEditing = false;
                editor.SceneRootElement.MovePointer(mouse, new(0, 768), 0);
                CheckEditorIsStationary();

                scene.Background.Mode = BackgroundMode.Video;
                SettleAt(1300);
                CheckNear(GetParallaxVisual(editor).EvaluateTranslation().X, -8.209566,
                    "Video mode did not restore preview parallax.");

                editor.SceneRootElement.MovePointer(mouse, new(1024, 0), 0);
                scene.Background.Mode = BackgroundMode.None;
                CheckEditorIsStationary();
                Check(scene.Background.ParallaxStrength == 200, "Mode switching changed the saved strength.");
                Check(ParallaxTimersCreated == 0, "Parallax created a DispatcherTimer.");
            }
            finally
            {
                lockView.Unload();
                editor.Unload();
            }
        });

        run("Mouse parallax matches Composition OutQuint easing, direction, saturation and strength", () =>
        {
            StartPresenterHost();
            var input = new Grid();
            var scene = new SceneSettings();
            var presenter = new ScenePresenter { Scene = scene, IsEditing = true, ParallaxInputSurface = input };
            var mouse = new Pointer(1, PointerDeviceType.Mouse);
            presenter.BackgroundViewportElement.Resize(1024, 768);
            presenter.Load();
            try
            {
                var visual = GetParallaxVisual(presenter);
                Check(ElementCompositionPreview.GetIsTranslationEnabled(presenter.BackgroundParallaxHostElement),
                    "Translation property was not enabled on the background parallax visual.");
                Check(visual.EvaluateCenterPoint() == new Vector3(512, 384, 0),
                    "Background parallax CenterPoint was not centered on the host visual.");

                AdvanceParallaxClockTo(16);
                var expectedInitialZoom = 1 + 0.02 * ParallaxMotionMath.EvaluateCubicBezier(
                    16.0 / 1000.0,
                    ParallaxMotionMath.OutQuintControlPoint1,
                    ParallaxMotionMath.OutQuintControlPoint2);
                CheckNear(visual.EvaluateScale().X, expectedInitialZoom,
                    "The initial zoom did not use the slower OutQuint cubic-bezier easing.");

                var moved = input.MovePointer(mouse, new(1024, 0), 0, handled: true);
                Check(moved.Handled && visual.EvaluateTranslation().X == 0,
                    "The handler changed routing or jumped to its target.");

                AdvanceParallaxClockTo(32);
                var translationAt32 = visual.EvaluateTranslation();
                var scaleAt32 = visual.EvaluateScale();
                var expectedXAt32 = 4.104783 * ParallaxMotionMath.EvaluateCubicBezier(
                    16.0 / 100.0,
                    ParallaxMotionMath.OutQuintControlPoint1,
                    ParallaxMotionMath.OutQuintControlPoint2);
                CheckNear(translationAt32.X, expectedXAt32, "The background did not ease in the direction of the mouse.");
                Check(scaleAt32.X >= 1 + translationAt32.X / 512,
                    "The background did not cover the viewport while zooming.");

                SettleAt(32);
                var settledTranslation = visual.EvaluateTranslation();
                var settledScale = visual.EvaluateScale();
                CheckNear(settledTranslation.X, 4.104783, "The right edge did not reach the osu!lazer offset.");
                CheckNear(settledTranslation.Y, -2.449916, "The top edge did not reach the osu!lazer offset.");
                CheckNear(settledScale.X, 1.02, "The default zoom was not 102%.");

                scene.Background.ParallaxStrength = 200;
                SettleAt(1300);
                CheckNear(visual.EvaluateTranslation().X, 8.209566, "200% parallax did not double the offset.");
                CheckNear(visual.EvaluateScale().Y, 1.04, "200% parallax did not double the zoom increment.");

                input.MovePointer(mouse, new(1400, 384), 0);
                SettleAt(2600);
                CheckNear(visual.EvaluateTranslation().X, 12.056676,
                    "Movement outside the viewport did not progressively saturate.");
                Check(visual.EvaluateTranslation().Y == 0, "The centered axis retained an offset.");

                input.ExitPointer(mouse, new(1500, 384));
                CheckNear(visual.EvaluateTranslation().X, 12.056676,
                    "Leaving the input surface unexpectedly reset the last mouse position.");
                Check(Compositor.ActiveKeyFrameAnimationCount == 0,
                    "Leaving the input surface started an animation.");

                input.MovePointer(mouse, new(99999, 384), 0);
                SettleAt(3900);
                CheckNear(visual.EvaluateTranslation().X, 20.48, "Distant input exceeded the maximum overscan.");

                scene.Background.ParallaxStrength = 100;
                SettleAt(5200);
                CheckNear(visual.EvaluateTranslation().X, 10.24,
                    "Reducing zoom at the edge did not settle at the new strength.");

                input.MovePointer(mouse, new(512, 384), 0);
                SettleAt(6500);
                var centered = visual.EvaluateTranslation();
                Check(centered.X == 0 && centered.Y == 0, "Returning the mouse to center did not zero the offset.");

                presenter.BackgroundViewportElement.Resize(1920, 1080);
                input.MovePointer(mouse, new(1920, 1080), 0);
                SettleAt(7800);
                var widescreen = visual.EvaluateTranslation();
                CheckNear(widescreen.X, 9.502171, "The widescreen horizontal offset did not use osu!lazer's aspect scaling.");
                CheckNear(widescreen.Y, 3.445194, "The widescreen vertical offset did not use osu!lazer's aspect scaling.");

                input.MovePointer(new Pointer(2, PointerDeviceType.Touch), new(0, 0), 0);
                input.MovePointer(new Pointer(3, PointerDeviceType.Pen), new(0, 0), 0);
                Check(Compositor.ActiveKeyFrameAnimationCount == 0,
                    "A non-mouse pointer changed the background target.");
                Check(ParallaxTimersCreated == 0, "Parallax created a DispatcherTimer.");
            }
            finally
            {
                presenter.Unload();
            }
        });

        run("Disabling, replacing or unloading the scene clears mouse parallax and disposes Composition resources", () =>
        {
            StartPresenterHost();
            var scene = new SceneSettings();
            var presenter = new ScenePresenter { Scene = scene };
            var mouse = new Pointer(1, PointerDeviceType.Mouse);
            presenter.BackgroundViewportElement.Resize(1024, 768);
            presenter.Load();
            var visual = GetParallaxVisual(presenter);
            try
            {
                presenter.SceneRootElement.MovePointer(mouse, new(0, 0), 0);
                SettleAt(0);
                CheckNear(visual.EvaluateTranslation().X, -4.104783, "The default input surface did not move the background.");

                scene.Background.ParallaxStrength = 0;
                presenter.SceneRootElement.MovePointer(mouse, new(0, 0), 0);
                Check(visual.EvaluateScale().X == 1 && visual.EvaluateTranslation().X == 0
                    && Compositor.ActiveKeyFrameAnimationCount == 0,
                    "0% did not immediately disable movement and scaling.");

                scene.Background = new BackgroundSettings { ParallaxStrength = 200 };
                presenter.SceneRootElement.MovePointer(mouse, new(0, 0), 0);
                SettleAt(1300);
                CheckNear(visual.EvaluateTranslation().X, -8.209566,
                    "Replacing the background settings did not re-enable tracking.");

                presenter.BackgroundViewportElement.Resize(512, 384);
                SettleAt(2600);
                var resized = visual.EvaluateTranslation();
                CheckNear(resized.X, -4.104783, "Resizing did not preserve the desktop UI's logical horizontal scale.");
                CheckNear(resized.Y, -2.449916, "Resizing did not preserve the desktop UI's logical vertical scale.");

                presenter.Scene = new SceneSettings();
                var reset = visual.EvaluateTranslation();
                Check(reset.X == 0 && reset.Y == 0, "The replacement scene inherited the previous offset.");
                SettleAt(3900);
                CheckNear(visual.EvaluateScale().X, 1.02, "The replacement scene inherited the previous strength.");

                presenter.SceneRootElement.MovePointer(mouse, new(512, 384), 0);
                Check(Compositor.ActiveKeyFrameAnimationCount > 0, "The new scene did not schedule Composition animation.");
            }
            finally
            {
                presenter.Unload();
            }

            presenter.SceneRootElement.MovePointer(mouse, new(0, 0), 0);
            Check(visual.EvaluateScale() == Vector3.One
                && visual.EvaluateTranslation() == Vector3.Zero
                && visual.EvaluateCenterPoint() == Vector3.Zero
                && Compositor.ActiveKeyFrameAnimationCount == 0
                && Compositor.CreatedObjects.All(obj => obj.IsDisposed)
                && ParallaxTimersCreated == 0,
                "Unloading retained Composition animations, non-identity visuals, undisposed objects, or timers.");
        });

        run("Static wallpaper follows Composition parallax through drag, rebound and dismissal", () =>
        {
            StartPresenterHost();
            var scene = new SceneSettings { Background = new BackgroundSettings { Mode = BackgroundMode.Image, ParallaxStrength = 200 } };
            LockScreen.OpenImage = () => new WallpaperStream();
            var presenter = new ScenePresenter { Scene = scene, ActualHeight = 720 };
            presenter.BackgroundViewportElement.Resize(1024, 768);
            presenter.Load();
            try
            {
                var background = (Grid)presenter.BackgroundViewportElement.Children.Single();
                Check(ReferenceEquals(background, presenter.BackgroundParallaxHostElement)
                    && background.Children.Contains(presenter.WallpaperElement)
                    && presenter.WallpaperBrush.ImageSource != null,
                    "Static wallpaper is not rendered inside the Composition parallax host.");
                var mouse = new Pointer(1, PointerDeviceType.Mouse);
                presenter.SceneRootElement.MovePointer(mouse, new(1024, 0), 0);
                SettleAt(0);
                var visual = GetParallaxVisual(presenter);
                var settledT = visual.EvaluateTranslation();
                var settledS = visual.EvaluateScale();
                double x = settledT.X;
                double y = settledT.Y;
                double zoom = settledS.X - 1;

                void CheckStrength(double expected)
                {
                    var t = visual.EvaluateTranslation();
                    var s = visual.EvaluateScale();
                    CheckNear(t.X, x * expected, "Horizontal parallax did not follow swipe progress.");
                    CheckNear(t.Y, y * expected, "Vertical parallax did not follow swipe progress.");
                    CheckNear(s.X, 1 + zoom * expected, "Parallax zoom did not follow swipe progress.");
                    CheckNear(s.Y, s.X, "Parallax zoom lost its aspect ratio.");
                }

                presenter.SetUnlockDragOffset(90);
                CheckStrength(0.5);
                presenter.SetUnlockDragOffset(270);
                CheckStrength(0);
                presenter.SceneRootElement.MovePointer(mouse, new(768, 384), 0);
                CheckStrength(0);
                Check(Compositor.ActiveKeyFrameAnimationCount == 0,
                    "Mouse movement restarted parallax easing during the swipe.");
                presenter.SceneRootElement.MovePointer(mouse, new(1024, 0), 0);
                CheckStrength(0);
                presenter.SetUnlockDragOffset(45);
                CheckStrength(0.75);

                presenter.PlayUnlockReturnAnimation();
                var rebound = Storyboard.LastCreated!;
                rebound.Advance(TimeSpan.FromMilliseconds(45));
                var opacity = presenter.BackgroundViewportElement.Opacity;
                Check(opacity is > 0.75 and < 1, "The rebound did not restore background opacity gradually.");
                CheckStrength(opacity);
                rebound.Advance(TimeSpan.FromMilliseconds(135));
                CheckStrength(1);

                presenter.SetUnlockDragOffset(90);
                presenter.PlayUnlockReturnAnimation();
                Storyboard.LastCreated!.Advance(TimeSpan.FromMilliseconds(20));
                opacity = presenter.BackgroundViewportElement.Opacity;
                var dismissal = presenter.PlayUnlockAnimationAsync();
                CheckStrength(opacity);
                var unlock = Storyboard.LastCreated!;
                Check(unlock.Children.Count == 3,
                    "Unlock Storyboard should contain only core transform and opacity animations.");

                AdvanceClockBy(75);
                unlock.Advance(TimeSpan.FromMilliseconds(75));
                var nextOpacity = presenter.BackgroundViewportElement.Opacity;
                Check(nextOpacity > 0 && nextOpacity < opacity, "The dismissal did not continue fading from the rebound frame.");
                CheckStrength(nextOpacity);

                AdvanceClockBy(225);
                unlock.Advance(TimeSpan.FromMilliseconds(225));
                Check(dismissal.IsCompletedSuccessfully, "Parallax held the dismissal storyboard open.");
                CheckStrength(0);
                Check(scene.Background.ParallaxStrength == 200, "The swipe changed the saved parallax setting.");
            }
            finally
            {
                presenter.Unload();
            }
        });

        run("The first lock view follows the mouse before unlock, without a compositor frame", () =>
        {
            StartPresenterHost();
            var scene = new SceneSettings();
            var editorWindow = Window.Current;
            var editor = new ScenePresenter { Scene = scene, IsEditing = true };
            editor.BackgroundViewportElement.Resize(1024, 768);
            editor.Load();
            var mouse = new Pointer(1, PointerDeviceType.Mouse);
            editor.SceneRootElement.MovePointer(mouse, new(0, 0), 0);

            var lockWindow = new Window();
            Window.Current = lockWindow;
            var page = new MainPage();
            var presenter = page.RootScenePresenter;
            presenter.BackgroundViewportElement.Resize(1024, 768);
            page.Load();
            presenter.Load();
            try
            {
                var lockVisual = GetParallaxVisual(presenter);
                var editorVisual = GetParallaxVisual(editor);
                Check(!ReferenceEquals(lockVisual.Compositor, editorVisual.Compositor),
                    "Lock view did not bind to its own window Compositor.");

                page.EnterPointer(mouse, new(1024, 384));
                presenter.Scene = scene;
                Check(Compositor.ActiveKeyFrameAnimationCount > 0 && ParallaxTimersCreated == 0,
                    "The lock view did not start Composition animations without a timer.");
                AdvanceParallaxClockTo(16);
                Check(lockVisual.EvaluateTranslation().X > 0 && Storyboard.LastCreated == null,
                    "The initial pointer made no visible progress before an unlock animation.");

                SettleAt(32);
                CheckNear(editorVisual.EvaluateTranslation().X, -4.104783, "The editor used the lock view's pointer.");
                CheckNear(lockVisual.EvaluateTranslation().X, 4.104783,
                    "The lock view lost the pointer received before scene load.");

                presenter.Scene = new SceneSettings { SceneId = scene.SceneId };
                CheckNear(lockVisual.EvaluateTranslation().X, 4.104783, "Reloading the same scene reset the current parallax.");
                Check(Compositor.ActiveKeyFrameAnimationCount == 0,
                    "Reloading an unchanged scene restarted parallax easing.");
            }
            finally
            {
                presenter.Unload();
                page.Unload();
                Window.Current = editorWindow;
                editor.Unload();
            }
        });

        run("A captured swipe cannot start pending parallax or change its displayed starting transform", () =>
        {
            StartPresenterHost();
            var page = new MainPage();
            var presenter = page.RootScenePresenter;
            presenter.Scene = new SceneSettings();
            presenter.ActualHeight = 720;
            presenter.BackgroundViewportElement.Resize(1024, 768);
            page.Load();
            presenter.Load();
            try
            {
                var visual = GetParallaxVisual(presenter);
                page.EnterPointer(new Pointer(1, PointerDeviceType.Mouse), new(1024, 600));
                var press = page.PressPointer(PointerDeviceType.Mouse, position: new(1024, 600));
                Check(page.CapturedPointer == press.Pointer, "The first press did not capture the mouse on the page.");
                Check(visual.EvaluateTranslation().X == 0 && visual.EvaluateScale().X == 1,
                    "Pressing before the first frame forced parallax to appear.");

                var move = page.MovePointer(press.Pointer, new(975, 510), 150_000);
                Check(move.Handled, "The page did not recognize the captured upward drag.");
                AdvanceParallaxClockTo(100);
                Check(visual.EvaluateTranslation().X == 0 && visual.EvaluateScale().X == 1
                    && Compositor.ActiveKeyFrameAnimationCount == 0,
                    "The swipe restarted the pending hover animation.");

                page.CancelPointer(press.Pointer);
                Storyboard.LastCreated!.Advance(TimeSpan.FromMilliseconds(180));
                page.MovePointer(press.Pointer, new(1024, 600), 0);
                SettleAt(200);
                double initialY = visual.EvaluateTranslation().Y;
                CheckNear(visual.EvaluateTranslation().X, 4.104783,
                    "The view did not resume normal mouse parallax after the rebound.");

                press = page.PressPointer(PointerDeviceType.Mouse, position: new(1024, 600));
                page.MovePointer(press.Pointer, new(975, 510), 150_000);
                CheckNear(visual.EvaluateTranslation().X, 4.104783 / 2,
                    "The captured move did not attenuate the horizontal position.");
                CheckNear(visual.EvaluateTranslation().Y, initialY / 2,
                    "The captured move changed the original vertical position during attenuation.");
                CheckNear(visual.EvaluateScale().X, 1.01, "The captured move did not attenuate zoom.");

                page.CancelPointer(press.Pointer);
                Storyboard.LastCreated!.Advance(TimeSpan.FromMilliseconds(180));
                CheckNear(visual.EvaluateTranslation().Y, initialY,
                    "Canceling the swipe did not restore the original offset on rebound.");
                SettleAt(1450);
                Check(visual.EvaluateTranslation().Y < initialY,
                    "Mouse tracking did not resume from the latest captured position.");
            }
            finally
            {
                presenter.Unload();
                page.Unload();
            }
        });

        run("Starting dismissal before the first hover tick does not bring pending parallax into view", () =>
        {
            StartPresenterHost();
            var presenter = new ScenePresenter { Scene = new SceneSettings(), ActualHeight = 720 };
            presenter.BackgroundViewportElement.Resize(1024, 768);
            presenter.Load();
            try
            {
                var visual = GetParallaxVisual(presenter);
                presenter.SceneRootElement.MovePointer(new Pointer(1, PointerDeviceType.Mouse), new(1024, 0), 0);
                Check(Compositor.ActiveKeyFrameAnimationCount > 0, "The hover update was not pending before unlock.");

                var dismissal = presenter.PlayUnlockAnimationAsync();
                var storyboard = Storyboard.LastCreated!;
                AdvanceParallaxClockTo(75);
                storyboard.Advance(TimeSpan.FromMilliseconds(75));
                Check(visual.EvaluateScale().X == 1 && visual.EvaluateTranslation().X == 0,
                    "Unlock made a pending parallax target visible.");
                AdvanceParallaxClockTo(300);
                storyboard.Advance(TimeSpan.FromMilliseconds(225));
                Check(dismissal.IsCompletedSuccessfully && Compositor.ActiveKeyFrameAnimationCount == 0,
                    "The unlock animation did not complete cleanly.");
            }
            finally
            {
                presenter.Unload();
            }
        });

        run("High-frequency retargeting, rapid strength scrubbing and rapid viewport resizing emit explicit 0.0f keyframes and advance smoothly", () =>
        {
            StartPresenterHost();
            var input = new Grid();
            var scene = new SceneSettings { Background = new BackgroundSettings { ParallaxStrength = 200 } };
            var presenter = new ScenePresenter { Scene = scene, IsEditing = true, ParallaxInputSurface = input };
            var mouse = new Pointer(1, PointerDeviceType.Mouse);
            presenter.BackgroundViewportElement.Resize(1024, 768);
            presenter.Load();
            try
            {
                var visual = GetParallaxVisual(presenter);
                input.MovePointer(mouse, new(0, 384), 0);
                SettleAt(0);
                CheckNear(visual.EvaluateTranslation().X, -8.209566, "Initial edge position did not settle.");

                // Continuous 2ms (500Hz) and 6ms (166Hz) sweeps must continuously advance during motion.
                var clockMs = 1200.0;
                foreach (var (steps, stepMs) in new[] { (100, 2.0), (34, 6.0) })
                {
                    var fromLeft = steps == 100;
                    var startX = fromLeft ? 0.0 : 1024.0;
                    var endX = fromLeft ? 1024.0 : 0.0;
                    var recordStart = Compositor.ActiveKeyFrameAnimations.Count;
                    var previousX = visual.EvaluateTranslation().X;
                    var initialX = previousX;
                    var advancedSteps = 0;

                    for (var step = 1; step <= steps; step++)
                    {
                        clockMs += stepMs;
                        AdvanceParallaxClockTo(clockMs);
                        var currentX = visual.EvaluateTranslation().X;
                        if (step > 1 && (fromLeft ? currentX > previousX : currentX < previousX))
                        {
                            advancedSteps++;
                        }

                        previousX = currentX;
                        var pointerX = startX + (endX - startX) * step / steps;
                        input.MovePointer(mouse, new(pointerX, 384), 0);
                    }

                    var offsetRecords = Compositor.ActiveKeyFrameAnimations
                        .Skip(recordStart)
                        .Where(r => r.PropertyName == "Offset")
                        .ToList();
                    Check(offsetRecords.Count == steps && offsetRecords.All(r => r.HasExplicitStartKeyFrame),
                        $"Missing explicit 0.0f keyframe during {stepMs}ms sweep (count={offsetRecords.Count}).");
                    Check(advancedSteps >= steps - 2,
                        $"Sweep @ {stepMs}ms stalled during continuous input ({advancedSteps}/{steps}).");
                    Check(Math.Abs(previousX - initialX) > 8.0,
                        $"Sweep @ {stepMs}ms did not advance meaningfully during sweep (dx={previousX - initialX}).");

                    clockMs += 25.0;
                    AdvanceParallaxClockTo(clockMs);
                    var coastX = visual.EvaluateTranslation().X;
                    Check(fromLeft ? coastX > previousX : coastX < previousX,
                        $"Sweep @ {stepMs}ms failed to coast smoothly after pointer stopped.");

                    SettleAt(clockMs);
                    clockMs += 1200.0;
                    CheckNear(visual.EvaluateTranslation().X, fromLeft ? 8.209566 : -8.209566,
                        $"Sweep @ {stepMs}ms did not settle at target endpoint.");
                }

                // Rapid 6ms ParallaxStrength scrub (0 -> 200) must advance scale smoothly without resetting to StartingValue.
                input.MovePointer(mouse, new(1024, 384), 0);
                SettleAt(clockMs);
                clockMs += 1200.0;
                scene.Background.ParallaxStrength = 0;
                var strengthRecordStart = Compositor.ActiveKeyFrameAnimations.Count;
                var prevScale = visual.EvaluateScale().X;
                var scaleAdvanced = 0;
                for (var step = 1; step <= 30; step++)
                {
                    clockMs += 6.0;
                    AdvanceParallaxClockTo(clockMs);
                    var currentScale = visual.EvaluateScale().X;
                    if (step > 1 && currentScale > prevScale)
                    {
                        scaleAdvanced++;
                    }

                    prevScale = currentScale;
                    scene.Background.ParallaxStrength = step * 200.0 / 30.0;
                }

                var scaleRecords = Compositor.ActiveKeyFrameAnimations
                    .Skip(strengthRecordStart)
                    .Where(r => r.PropertyName == "Scale")
                    .ToList();
                Check(scaleRecords.Count == 30 && scaleRecords.All(r => r.HasExplicitStartKeyFrame),
                    $"Rapid strength scrub missed explicit 0.0f Scale keyframes (count={scaleRecords.Count}).");
                Check(scaleAdvanced >= 28 && prevScale > 1.003,
                    $"Rapid strength scrub stalled Scale animation (advanced={scaleAdvanced}, scale={prevScale}).");
                SettleAt(clockMs);
                clockMs += 1200.0;
                CheckNear(visual.EvaluateScale().X, 1.04, "Rapid strength scrub did not settle at 104% scale.");

                // Rapid viewport shrinks during active return-to-center motion must clamp start offsets and retain explicit 0.0f keyframes.
                input.MovePointer(mouse, new(99999, 384), 0);
                SettleAt(clockMs);
                clockMs += 1200.0;
                CheckNear(visual.EvaluateTranslation().X, 20.48, "Saturated edge offset did not settle.");

                var resizeRecordStart = Compositor.ActiveKeyFrameAnimations.Count;
                input.MovePointer(mouse, new(512, 384), 0);
                for (var step = 1; step <= 5; step++)
                {
                    clockMs += 2.0;
                    AdvanceParallaxClockTo(clockMs);
                    var width = 1024.0 - step * 102.4;
                    var height = 768.0 - step * 76.8;
                    presenter.BackgroundViewportElement.Resize(width, height);
                    input.MovePointer(mouse, new(width * 0.5, height * 0.5), 0);
                    Check(Math.Abs(visual.EvaluateTranslation().X) <= width * 0.02 + 1e-4,
                        $"Rapid viewport resize exceeded clamped margin (width={width}, x={visual.EvaluateTranslation().X}).");
                }

                var resizeRecords = Compositor.ActiveKeyFrameAnimations
                    .Skip(resizeRecordStart)
                    .Where(r => r.PropertyName == "Offset")
                    .ToList();
                Check(resizeRecords.Count > 0 && resizeRecords.All(r => r.HasExplicitStartKeyFrame),
                    "Viewport resize animation omitted explicit 0.0f keyframe.");
                SettleAt(clockMs);
                CheckNear(visual.EvaluateTranslation().X, 0, "Viewport resize return did not settle at center.");
            }
            finally
            {
                presenter.Unload();
            }
        });

        run("AttitudeParallaxStrength defaults to 0 so legacy disabled scenes stay stationary without subscribing", () =>
        {
            AutoJsonPolymorphicRegistrationHelper.DiscoverAndRegisterForAssembly(typeof(SceneSettings).Assembly);
            var options = new JsonSerializerOptions
            {
                TypeInfoResolver = AutoJsonPolymorphicRegistrationHelper.CreateJsonTypeInfoResolver()
            };

            var defaults = new BackgroundSettings();
            Check(defaults.ParallaxStrength == 100 && defaults.AttitudeParallaxStrength == 0,
                "BackgroundSettings did not default ParallaxStrength to 100 and AttitudeParallaxStrength to 0.");

            defaults.AttitudeParallaxStrength = double.NaN;
            Check(defaults.AttitudeParallaxStrength == 0, "NaN AttitudeParallaxStrength did not fall back to 0.");

            var legacyDisabled = JsonSerializer.Deserialize<BackgroundSettings>("""{"Mode":0,"ParallaxStrength":0}""", options)!;
            Check(legacyDisabled.ParallaxStrength == 0 && legacyDisabled.AttitudeParallaxStrength == 0,
                "Legacy BackgroundSettings without AttitudeParallaxStrength did not default attitude strength to 0.");

            var explicitAttitude = JsonSerializer.Deserialize<BackgroundSettings>("""{"ParallaxStrength":0,"AttitudeParallaxStrength":120}""", options)!;
            Check(explicitAttitude.ParallaxStrength == 0 && explicitAttitude.AttitudeParallaxStrength == 120,
                "Explicit AttitudeParallaxStrength was not preserved during deserialization.");

            var source = new FakeAccelerometerSource
            {
                InitialSnapshot = new AccelerometerSnapshot
                {
                    IsAvailable = true,
                    Acceleration = new Vector3(0f, -0.9f, -0.43589f),
                    Timestamp = DateTimeOffset.UnixEpoch
                }
            };
            StartPresenterHost(source);
            Window.Current.SetVisible(true);
            var scene = new SceneSettings { Background = legacyDisabled };
            var presenter = new ScenePresenter { Scene = scene };
            presenter.BackgroundViewportElement.Resize(1024, 768);
            presenter.Load();
            try
            {
                source.Publish(new AccelerometerSnapshot
                {
                    IsAvailable = true,
                    Acceleration = new Vector3(0.45f, -0.8f, -0.39686f),
                    Timestamp = DateTimeOffset.UnixEpoch.AddMilliseconds(32)
                });
                SettleAt(0);
                var visual = GetParallaxVisual(presenter);
                CheckNear(visual.EvaluateScale().X, 1, "Legacy disabled parallax scene still scaled the background.");
                CheckNear(visual.EvaluateTranslation().X, 0, "Legacy disabled parallax scene still moved with attitude.");
                Check(source.WatchCount == 0, "Legacy disabled parallax scene unexpectedly subscribed to the accelerometer.");
            }
            finally
            {
                presenter.Unload();
            }
        });

        run("Failed accelerometer subscription does not zoom background and availability changes sync scale cleanly", () =>
        {
            var source = new FakeAccelerometerSource
            {
                IsSupported = true,
                FailWatchWithUnavailable = true
            };
            StartPresenterHost(source);
            Window.Current.SetVisible(true);
            var scene = new SceneSettings
            {
                Background = new BackgroundSettings
                {
                    ParallaxStrength = 0,
                    AttitudeParallaxStrength = 200
                }
            };
            var presenter = new ScenePresenter { Scene = scene };
            presenter.BackgroundViewportElement.Resize(1024, 768);
            presenter.Load();
            try
            {
                SettleAt(0);
                var visual = GetParallaxVisual(presenter);
                Check(source.WatchCount == 1, "Presenter did not attempt to subscribe to supported accelerometer.");
                CheckNear(visual.EvaluateScale().X, 1, "Failed accelerometer watch still zoomed the background.");
                CheckNear(visual.EvaluateTranslation().X, 0, "Failed accelerometer watch still translated the background.");
            }
            finally
            {
                presenter.Unload();
            }

            var liveSource = new FakeAccelerometerSource
            {
                IsSupported = true,
                InitialSnapshot = null
            };
            StartPresenterHost(liveSource);
            Window.Current.SetVisible(true);
            var livePresenter = new ScenePresenter { Scene = scene };
            livePresenter.BackgroundViewportElement.Resize(1024, 768);
            livePresenter.Load();
            try
            {
                SettleAt(0);
                var visual = GetParallaxVisual(livePresenter);
                Check(liveSource.ActiveWatchCount == 1, "Presenter did not keep accelerometer subscription active.");
                CheckNear(visual.EvaluateScale().X, 1, "Background zoomed before any available accelerometer reading arrived.");

                liveSource.Publish(new AccelerometerSnapshot
                {
                    IsAvailable = true,
                    Acceleration = new Vector3(0f, -0.9f, -0.43589f),
                    Timestamp = DateTimeOffset.UnixEpoch
                });
                SettleAt(1200);
                CheckNear(visual.EvaluateScale().X, 1.04, "Background did not zoom once accelerometer reading became available.");

                liveSource.Publish(new AccelerometerSnapshot
                {
                    IsAvailable = true,
                    Acceleration = new Vector3(0.45f, -0.8f, -0.39686f),
                    Timestamp = DateTimeOffset.UnixEpoch.AddMilliseconds(400)
                });
                SettleAt(2400);
                Check(visual.EvaluateTranslation().X > 1, "Background did not translate with available accelerometer tilt.");

                liveSource.Publish(AccelerometerSnapshot.Unavailable);
                SettleAt(3600);
                CheckNear(visual.EvaluateScale().X, 1, "Background did not reset scale when accelerometer became unavailable.");
                CheckNear(visual.EvaluateTranslation().X, 0, "Background did not reset translation when accelerometer became unavailable.");
            }
            finally
            {
                livePresenter.Unload();
            }
        });

        run("Dragging the 3D device follows screen axes, flips gravity and wraps continuously past the back", () =>
        {
            var simulator = new SimulatedAccelerometerSource(new ManualParallaxClock());
            var reading = AccelerometerSnapshot.Unavailable;
            using var watch = simulator.Watch(next => reading = next);
            var timer = DispatcherTimer.LastCreated!;
            for (var i = 0; i < 4; i++)
            {
                simulator.OrientationIndex = i;
                simulator.DragFrom(0, 0, new Vector2(30, 0));
                timer.Advance();
                CheckNear(reading.Acceleration.X, 0.5, "Dragging right ignored display orientation.");
                simulator.DragFrom(0, 0, new Vector2(0, 30));
                timer.Advance();
                CheckNear(reading.Acceleration.Y, -0.5, "Dragging down ignored display orientation.");
                simulator.DragFrom(0, 0, new Vector2(180, 0));
                timer.Advance();
                CheckNear(reading.Acceleration.Z, 1, "Turning the screen face down did not reverse gravity.");
            }

            simulator.ResetPose();
            simulator.DragFrom(170, -170, new Vector2(20, -20));
            Check(simulator.HorizontalTilt == -170 && simulator.VerticalTilt == 170,
                "Dragging across the back stopped at a slider limit.");
            simulator.ResetPose();
            timer.Advance();
            Check(reading.Orientation == AccelerometerOrientation.Landscape && reading.Acceleration == -Vector3.UnitZ,
                "Reset did not restore the initial face-up pose.");
        });

        run("Preview simulator streams unit gravity, recalibrates on rotation and recovers without hardware", () =>
        {
            var hardware = new FakeAccelerometerSource { IsSupported = false };
            StartPresenterHost(hardware);
            Window.Current.SetVisible(true);
            var settings = IAppHost.GetRequiredService<SettingsService>().Settings;
            settings.IsDebugOptionsEnabled = true;
            settings.IsSensorDebugEnabled = true;
            var page = new ScenePreviewPage();
            page.Load();
            var presenter = page.RootScenePresenter;
            var background = new BackgroundSettings { ParallaxStrength = 0 };
            presenter.Scene = new SceneSettings { Background = background };
            presenter.BackgroundViewportElement.Resize(1024, 768);
            presenter.Load();
            try
            {
                var simulator = page.Simulator;
                Check(simulator.IsEnabled && !simulator.IsSampling, "Zero strength started continuous sampling.");
                background.AttitudeParallaxStrength = 200;
                var service = presenter.AccelerometerServiceOverride!;
                var timer = DispatcherTimer.LastCreated!;
                var visual = GetParallaxVisual(presenter);
                Check(service.IsSupported && service.State.Acceleration == -Vector3.UnitZ && timer.IsEnabled,
                    "Preview did not establish a flat baseline without hardware.");
                var orientations = new[]
                {
                    AccelerometerOrientation.Landscape, AccelerometerOrientation.Portrait,
                    AccelerometerOrientation.LandscapeFlipped, AccelerometerOrientation.PortraitFlipped
                };
                var directions = new[] { Vector3.UnitX, -Vector3.UnitY, -Vector3.UnitX, Vector3.UnitY };
                for (var i = 0; i < orientations.Length; ++i)
                {
                    simulator.OrientationIndex = i;
                    AdvanceClockBy(1200);
                    Check(visual.EvaluateTranslation().Length() < 0.01f, "Rotation retained the previous offset.");
                    simulator.HorizontalTilt = i % 2 == 0 ? 30 : -30;
                    for (var j = 0; j < 30; ++j)
                    {
                        var previous = service.State.Timestamp;
                        AdvanceClockBy(16);
                        timer.Advance();
                        Check(service.State.Timestamp > previous, "Stationary simulated readings stopped advancing.");
                    }
                    var reading = service.State;
                    Check(reading.Orientation == orientations[i], "Wrong orientation in the simulated snapshot.");
                    CheckNear(reading.Acceleration.Length(), 1, "Simulated gravity was not normalized.");
                    CheckNear(Vector3.Dot(reading.Acceleration, directions[i]), i % 2 == 0 ? 0.5 : -0.5,
                        "Reading did not rotate with the display.");
                    AdvanceClockBy(1200);
                    Check(visual.EvaluateTranslation().Length() > 4, "Continuous tilt did not move the preview.");
                }

                simulator.IsFailed = true;
                AdvanceClockBy(1200);
                Check(!timer.IsEnabled && !service.State.IsAvailable, "Failure kept publishing valid readings.");
                CheckNear(visual.EvaluateScale().X, 1, "Failed preview sensor retained zoom.");
                simulator.VerticalTilt = 20;
                simulator.IsFailed = false;
                AdvanceClockBy(1200);
                Check(timer.IsEnabled && service.State.IsAvailable, "Sensor did not recover on the same lease.");
                CheckNear(visual.EvaluateTranslation().Length(), 0, "Recovery did not establish a fresh baseline.");
                simulator.VerticalTilt = -20;
                timer.Advance();
                AdvanceClockBy(1200);
                Check(visual.EvaluateTranslation().Length() > 1, "Vertical tilt did not move the recovered preview.");
                Window.Current.SetVisible(false);
                Check(!timer.IsEnabled && timer.TickSubscribers == 0, "Hidden preview leaked a timer.");
                Window.Current.SetVisible(true);
                Check(simulator.IsSampling && hardware.WatchCount == 0, "Resume used hardware or lost simulation.");
            }
            finally
            {
                page.Unload();
                presenter.Unload();
            }
            Check(!page.Simulator.IsSampling, "Unloaded preview kept sampling.");
        });

        run("Sensor debug requires opt-in and never replaces or interrupts a shared hardware watch", () =>
        {
            var hardware = new FakeAccelerometerSource
            {
                InitialSnapshot = new AccelerometerSnapshot
                {
                    IsAvailable = true,
                    Acceleration = -Vector3.UnitZ,
                    Timestamp = DateTimeOffset.UnixEpoch
                }
            };
            StartPresenterHost(hardware);
            Window.Current.SetVisible(true);
            var settings = IAppHost.GetRequiredService<SettingsService>().Settings;
            settings.IsSensorDebugEnabled = true;
            Check(!settings.IsSensorDebugEnabled, "Sensor debug bypassed the debug menu.");
            settings.IsDebugOptionsEnabled = true;
            var service = IAppHost.GetRequiredService<IAccelerometerService>();
            using var otherView = service.Acquire();
            var page = new ScenePreviewPage();
            page.Load();
            var presenter = page.RootScenePresenter;
            presenter.Scene = new SceneSettings
            {
                Background = new BackgroundSettings { ParallaxStrength = 0, AttitudeParallaxStrength = 200 }
            };
            presenter.BackgroundViewportElement.Resize(1024, 768);
            presenter.Load();
            try
            {
                Check(!page.Simulator.IsEnabled && presenter.AccelerometerServiceOverride == null,
                    "Debug menu alone replaced the hardware service.");
                settings.IsSensorDebugEnabled = true;
                Check(page.Simulator.IsSampling && !JsonSerializer.Serialize(settings).Contains("IsSensorDebugEnabled"),
                    "Simulator failed to start or persisted its opt-in.");
                page.Simulator.IsFailed = true;
                Check(service.State.IsAvailable && hardware.ActiveWatchCount == 1, "Simulated outage affected hardware.");
                settings.IsSensorDebugEnabled = false;
                Check(!page.Simulator.IsSampling && presenter.AccelerometerServiceOverride == null,
                    "Disabling sensor debug did not detach the simulator.");
                hardware.Publish(hardware.InitialSnapshot with
                {
                    Acceleration = new Vector3(0.6f, 0, -0.8f),
                    Timestamp = DateTimeOffset.UnixEpoch.AddSeconds(1)
                });
                AdvanceClockBy(1200);
                Check(GetParallaxVisual(presenter).EvaluateTranslation().X > 1, "Preview ignored hardware after disabling.");
                settings.IsSensorDebugEnabled = true;
                settings.IsDebugOptionsEnabled = false;
                Check(!settings.IsSensorDebugEnabled && !page.Simulator.IsEnabled && hardware.WatchCount == 1,
                    "Disabling the debug menu retained simulation or restarted hardware.");
            }
            finally
            {
                presenter.Unload();
                page.Unload();
            }
            otherView.Dispose();
            Check(hardware.ActiveWatchCount == 0, "Preview retained a hardware lease.");
        });

        run("Viewport resize preserves attitude baseline while display orientation changes rebuild baseline including 180 degree flips", () =>
        {
            var source = new FakeAccelerometerSource
            {
                IsSupported = true,
                InitialSnapshot = new AccelerometerSnapshot
                {
                    IsAvailable = true,
                    Acceleration = new Vector3(0f, -0.9f, -0.43589f),
                    Timestamp = DateTimeOffset.UnixEpoch,
                    Orientation = AccelerometerOrientation.Landscape
                }
            };
            StartPresenterHost(source);
            Window.Current.SetVisible(true);
            var scene = new SceneSettings
            {
                Background = new BackgroundSettings
                {
                    ParallaxStrength = 0,
                    AttitudeParallaxStrength = 100
                }
            };
            var presenter = new ScenePresenter { Scene = scene };
            presenter.BackgroundViewportElement.Resize(1025, 768);
            presenter.Load();
            try
            {
                SettleAt(0);
                // 发送多次倾斜读数使 80ms 低通滤波充分收敛。
                for (var step = 1; step <= 20; step++)
                {
                    source.Publish(new AccelerometerSnapshot
                    {
                        IsAvailable = true,
                        Acceleration = new Vector3(0.45f, -0.8f, -0.39686f),
                        Timestamp = DateTimeOffset.UnixEpoch.AddMilliseconds(step * 40),
                        Orientation = AccelerometerOrientation.Landscape
                    });
                }

                SettleAt(1200);
                var visual = GetParallaxVisual(presenter);
                var offsetAtWide = visual.EvaluateTranslation().X;
                Check(offsetAtWide > 5, $"Expected positive attitude offset before resize, got {offsetAtWide}.");

                // 仅调整窗口尺寸（跨越宽高比阈值 1025x768 -> 700x768），不改变实际显示方向，应保留姿态基准并按新视口宽度重算像素偏移。
                presenter.BackgroundViewportElement.Resize(700, 768);
                SettleAt(2400);
                var offsetAtNarrow = visual.EvaluateTranslation().X;
                CheckNear(offsetAtNarrow, offsetAtWide * (700.0 / 1025.0),
                    "Viewport resize unexpectedly reset the attitude baseline instead of scaling pixel offset.");

                // 视口尺寸保持不变，模拟 180° 翻转（Landscape -> LandscapeFlipped），新坐标系下的首个有效读数应重建基准并归零偏移。
                source.Publish(new AccelerometerSnapshot
                {
                    IsAvailable = true,
                    Acceleration = new Vector3(-0.45f, -0.8f, -0.39686f),
                    Timestamp = DateTimeOffset.UnixEpoch.AddMilliseconds(900),
                    Orientation = AccelerometerOrientation.LandscapeFlipped
                });
                SettleAt(3600);
                CheckNear(visual.EvaluateTranslation().X, 0,
                    "180 degree orientation change did not rebuild baseline from the first reading in the new coordinate frame.");

                // 在新坐标系下相对新基准继续倾斜，应产生新的偏移。
                for (var step = 1; step <= 20; step++)
                {
                    source.Publish(new AccelerometerSnapshot
                    {
                        IsAvailable = true,
                        Acceleration = new Vector3(0f, -0.9f, -0.43589f),
                        Timestamp = DateTimeOffset.UnixEpoch.AddMilliseconds(900 + step * 40),
                        Orientation = AccelerometerOrientation.LandscapeFlipped
                    });
                }

                SettleAt(4800);
                Check(visual.EvaluateTranslation().X > 3,
                    "Attitude parallax did not respond relative to the rebuilt baseline after 180 degree flip.");
            }
            finally
            {
                presenter.Unload();
            }
        });
    }

    private sealed class WallpaperStream : Windows.Storage.Streams.IRandomAccessStream
    {
        public Task DecodeAsync() => Task.CompletedTask;

        public void Dispose() { }
    }

    private static void CheckNear(double actual, double expected, string message) =>
        Check(Math.Abs(actual - expected) < 0.00001, $"{message} Expected {expected}, got {actual}.");

    private static void StartPresenterHost(IAccelerometerSource? accelerometerSource = null)
    {
        IAppHost.Host = new HostBuilder().ConfigureServices(services =>
        {
            services.AddLogging();
            services.AddSingleton<FeatureRegistryService>();
            services.AddSingleton<IFeatureService, FeatureService>();
            services.AddSingleton<TimeProvider, ManualParallaxClock>();
            services.AddSingleton(provider => new SettingsService(
                provider.GetRequiredService<Microsoft.Extensions.Logging.ILogger<SettingsService>>(),
                Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, "Settings.json")));
            if (accelerometerSource != null)
            {
                services.AddSingleton(accelerometerSource);
                services.AddSingleton<AccelerometerService>();
                services.AddSingleton<IAccelerometerService>(provider => provider.GetRequiredService<AccelerometerService>());
            }
        }).Build();
    }

    private static void SettleAt(double start)
    {
        AdvanceParallaxClockTo(start + 1200);
        Check(Compositor.ActiveKeyFrameAnimationCount == 0,
            "Composition keyframe animations stayed active after settling.");
    }

    private static void AdvanceParallaxClockTo(double milliseconds)
    {
        var clock = (ManualParallaxClock)IAppHost.GetRequiredService<TimeProvider>();
        clock.Timestamp = TimeSpan.FromMilliseconds(milliseconds).Ticks;
    }

    private static void AdvanceClockBy(double milliseconds)
    {
        var clock = (ManualParallaxClock)IAppHost.GetRequiredService<TimeProvider>();
        clock.Timestamp += TimeSpan.FromMilliseconds(milliseconds).Ticks;
    }

    private sealed class ManualParallaxClock : TimeProvider
    {
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        internal long Timestamp { get; set; }
        public override long GetTimestamp() => Timestamp;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddTicks(Timestamp);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new Exception(message);
        }
    }
}
