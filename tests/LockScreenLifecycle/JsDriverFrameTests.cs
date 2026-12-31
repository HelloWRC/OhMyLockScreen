using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using OhMyLockScreen.Models;
using OhMyLockScreen.Services;
using OhMyLockScreen.Shared.Abstractions.Services.SystemStatus;
using OhMyLockScreen.Shared.Models.Scene;
using OhMyLockScreen.Shared.Models.SystemStatus;
using Windows.Storage;
using Windows.UI.Xaml.Media;

internal static partial class JsDriverTests
{
    private static SettingsService FrameSettings() =>
        new(NullLogger<SettingsService>.Instance, Path.Combine(ApplicationData.Current.LocalFolder.Path, "Settings.json"));

    private static void FrameLimits()
    {
        var clock = new DriverClock();
        var system = new Status();
        using var settings = FrameSettings();
        settings.ReloadSettings();
        using var f = new Fixture(services =>
        {
            services.AddSingleton<TimeProvider>(clock);
            services.AddSingleton<ISystemStatusService>(system);
            services.AddSingleton(settings);
        });
        f.Layer.SetJsDriver(Spacing, Script("useSceneTime(); let frames = 0; return () => ++frames;"));
        var rotation = new LayerSettings();
        rotation.SetJsDriver(Spacing, Script("return useLinear(90);"));
        using var first = f.Attach();
        using var second = f.Attach(scene: new SceneSettings { Layers = [rotation] });
        Check(system.Leases == 1, "Scenes on the same view did not share the frame policy.");

        void Verify(int refreshRate, int expected)
        {
            var before = f.Layer.Spacing;
            var angle = rotation.Spacing;
            long ticks = 0;
            for (var i = 1; i <= refreshRate; i++)
            {
                var next = TimeSpan.TicksPerSecond * i / refreshRate;
                clock.Advance(TimeSpan.FromTicks(next - ticks));
                ticks = next;
                f.RenderFrame();
            }

            var frames = f.Layer.Spacing - before;
            Check(Math.Abs(frames - expected) <= 1, $"At {refreshRate} Hz expected {expected} updates, got {frames}.");
            Check(Math.Abs(rotation.Spacing - angle - 90) <= 3.1, "Changing the frame rate changed the animation speed.");
        }

        var battery = new SystemStatusSnapshot { Availability = SystemStatusAvailability.Available, IsPluggedIn = false };
        Verify(144, 144);
        system.Publish(SystemStatusKind.Battery, battery);
        Verify(144, 30);
        Verify(60, 30);
        settings.Settings.JsDriverFrameRateOnBattery = JsDriverFrameRate.Fps60;
        Verify(144, 60);
        Verify(120, 60);
        system.Publish(SystemStatusKind.Battery, battery with { IsPluggedIn = true, IsCharging = false });
        Verify(120, 120);
        settings.Settings.JsDriverFrameRatePluggedIn = JsDriverFrameRate.Fps30;
        Verify(120, 30);
        settings.ReloadSettings();
        Check(settings.Settings.JsDriverFrameRateOnBattery == JsDriverFrameRate.Fps60 &&
            settings.Settings.JsDriverFrameRatePluggedIn == JsDriverFrameRate.Fps30, "Frame limits did not persist.");
        settings.Settings.JsDriverFrameRatePluggedIn = JsDriverFrameRate.Fps60;
        Verify(60, 60);
        first.Dispose();
        second.Dispose();
        Check(system.Leases == 0 && !CompositionTarget.HasSubscribers, "Frame clock outlived its scenes.");
    }

    private static void FrameBatches()
    {
        var clock = new DriverClock();
        using var settings = FrameSettings();
        settings.Settings.JsDriverFrameRatePluggedIn = JsDriverFrameRate.Fps30;
        using var f = new Fixture(services =>
        {
            services.AddSingleton<TimeProvider>(clock);
            services.AddSingleton(settings);
        });
        f.Layer.SetJsDriver(Spacing, Script("const p = usePulse(); const v = useValue(); return () => p() + v();"));
        using var first = f.Attach();
        Check(!CompositionTarget.HasSubscribers, "An idle event source kept rendering.");
        f.Source.Publish(1);
        f.Dispatcher.Drain();
        Check(f.Source.Reads == 1 && f.Layer.Spacing == 1.3, "Event bypassed the rendering clock.");
        f.RenderFrame();
        Check(f.Layer.Spacing == 1.8 && !CompositionTarget.HasSubscribers, "Event source did not return to idle.");
        for (var i = 1; i <= 3; i++)
        {
            clock.Advance(TimeSpan.FromMilliseconds(10));
            f.Source.Publish(i);
            f.Layer.Spacing = i * 10;
            f.RenderFrame();
        }
        Check(f.Source.Reads == 2 && f.Layer.Spacing == 1.8, "Short bursts bypassed the limit.");
        clock.Advance(TimeSpan.FromMilliseconds(4));
        f.RenderFrame();
        Check(f.Source.Reads == 3 && f.Layer.Spacing == 33, "Latest event or base value was lost.");

        var mixed = new LayerSettings();
        mixed.SetJsDriver(Spacing, Script("const t = useSceneTime(), p = usePulse(); return () => t() + p();"));
        f.Scene.Layers.Add(mixed);
        using var second = f.Attach();
        first.SetVisible(false);
        f.Source.Publish(4);
        clock.Advance(TimeSpan.FromMilliseconds(34));
        f.RenderFrame();
        Check(f.Layer.Spacing == 34 && mixed.Spacing == 72 && f.Source.Reads == 5,
            "Two visible consumers did not share the latest sample.");
        second.SetVisible(false);
        Check(!CompositionTarget.HasSubscribers, "All presenters are hidden but a frame is still requested.");
        f.Source.Publish(5);
        f.Source.Publish(6);
        clock.Advance(TimeSpan.FromSeconds(2));
        f.RenderFrame();
        Check(f.Layer.Spacing == 34 && mixed.Spacing == 72 && f.Source.Reads == 5, "Hidden scene evaluated.");
        first.SetVisible(true);
        f.RenderFrame();
        Check(f.Layer.Spacing == 36 && mixed.Spacing == 2074 && f.Source.Reads == 6, "Resume replayed hidden frames or reset time.");
        clock.Advance(TimeSpan.FromMilliseconds(34));
        f.RenderFrame();
        Check(mixed.Spacing == 2108 && f.Source.Reads == 7, "Animation did not continue.");
        f.Scene.Layers.Remove(mixed);
        Check(!CompositionTarget.HasSubscribers, "Removing the last animation left an active rendering subscription.");
    }

    private static void NextFrame()
    {
        var status = new Status();
        using var settings = FrameSettings();
        using var f = new Fixture(services =>
        {
            services.AddSingleton(settings);
            services.AddSingleton<ISystemStatusService>(status);
        });
        f.Layer.SetJsDriver(Spacing, Script("const value = useValue(); return () => value() * 2;"));
        using var first = f.Attach();
        for (var i = 1; i <= 5; i++)
        {
            f.Layer.Spacing = i;
            f.RenderFrame();
            Check(f.Layer.Spacing == i * 2 && !CompositionTarget.HasSubscribers,
                "Editing a base value created a continuous animation.");
        }
        Check(status.Acquisitions == 1, "Base edits repeatedly reattached native power observers.");

        var secondLayer = new LayerSettings();
        var eventOnly = new LayerSettings();
        var counter = Script("useSceneTime(); let count = 0; return () => ++count;");
        f.Layer.SetJsDriver(Spacing, counter);
        secondLayer.SetJsDriver(Spacing, counter);
        eventOnly.SetJsDriver(Spacing, Script("return usePulse();"));
        using var second = f.Attach(scene: new SceneSettings { Layers = [secondLayer, eventOnly] });
        f.Layer.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(LayerSettings.Spacing) && f.Layer.Spacing == 2)
            {
                f.Source.Publish(7);
                f.Source.Publish(8);
            }
        };
        f.RenderFrame();
        Check(f.Layer.Spacing == 2 && secondLayer.Spacing == 2 && eventOnly.Spacing == 0.5,
            "A notification during submission entered the current frame.");
        f.RenderFrame();
        Check(eventOnly.Spacing == 8 && f.Source.Reads == 2, "Reentrant updates did not reach the next frame exactly once.");
    }
}
