using System.Numerics;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OhMyLockScreen.Core.Helpers.Serialization;
using OhMyLockScreen.Controls.Editor;
using OhMyLockScreen.Models.Features.Animation;
using OhMyLockScreen.Services.FeatureHost;
using OhMyLockScreen.Services.Features.Animation;
using OhMyLockScreen.Core;
using OhMyLockScreen.Shared.Abstractions.Services.FeatureHost;
using OhMyLockScreen.Shared.Controls.Scene;
using OhMyLockScreen.Shared.Extensions.FeatureHost;
using OhMyLockScreen.Shared.Models.FeatureHost;
using OhMyLockScreen.Shared.Models.Scene;
using OhMyLockScreen.Shared.Services.FeatureHost;
using Windows.UI.Composition;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Hosting;
using Windows.UI.Xaml.Media.Animation;

internal static class LayerLockScreenAnimationTests
{
    private const string FeatureId = LockScreenAnimationFeature.Id;

    internal static void Run(Action<string, Action> run)
    {
        run("LockScreenAnimationFeature targets only LayerPresenter and uses expected defaults", () =>
        {
            StartHost();
            var registry = IAppHost.GetRequiredService<FeatureRegistryService>();
            var registration = registry.Find(FeatureId);
            Check(registration != null, "LockScreenAnimationFeature was not registered.");
            Check(registration!.TargetType == typeof(LayerPresenter)
                && registration.TargetType.IsAssignableFrom(typeof(LayerPresenter))
                && !registration.TargetType.IsAssignableFrom(typeof(ComponentPresenter))
                && !registration.TargetType.IsAssignableFrom(typeof(ScenePresenter)),
                "LockScreenAnimationFeature did not restrict its target to LayerPresenter.");
            Check(registration.ClientSettingsType == typeof(LockScreenAnimationFeatureSettings)
                && registration.SettingsType == typeof(LockScreenAnimationSettingsControl),
                "LockScreenAnimationFeature metadata did not match its settings model or control.");

            var defaults = new LockScreenAnimationFeatureSettings();
            Check(LayerTransitionMath.DefaultEntranceDurationMs == 667,
                "DefaultEntranceDurationMs did not equal 667 ms.");
            Check(defaults.EntrancePreset == LayerEntranceAnimationPreset.ZoomOut
                && defaults.ExitPreset == LayerExitAnimationPreset.SlideUp
                && defaults.EntranceDurationMs == LayerTransitionMath.DefaultEntranceDurationMs
                && defaults.EntranceDelayMs == LayerTransitionMath.DefaultEntranceDelayMs
                && defaults.Intensity == LayerTransitionMath.DefaultIntensity,
                "LockScreenAnimationFeatureSettings defaults did not match LayerTransitionSpec.Default.");
        });

        run("LockScreenAnimationFeatureSettings sanitizes values and round-trips through polymorphic JSON", () =>
        {
            AutoJsonPolymorphicRegistrationHelper.DiscoverAndRegisterForAssembly(typeof(SceneSettings).Assembly);
            AutoJsonPolymorphicRegistrationHelper.DiscoverAndRegisterForAssembly(typeof(LockScreenAnimationFeature).Assembly);

            var settings = new LockScreenAnimationFeatureSettings
            {
                EntrancePreset = (LayerEntranceAnimationPreset)999,
                ExitPreset = (LayerExitAnimationPreset)(-5),
                EntranceDurationMs = 50,
                EntranceDelayMs = 5000,
                Intensity = -20
            };

            Check(settings.EntrancePreset == LayerTransitionMath.DefaultEntrancePreset, "Invalid entrance preset was not sanitized.");
            Check(settings.ExitPreset == LayerTransitionMath.DefaultExitPreset, "Invalid exit preset was not sanitized.");
            Check(settings.EntranceDurationMs == LayerTransitionMath.MinEntranceDurationMs, "Low duration was not clamped.");
            Check(settings.EntranceDelayMs == LayerTransitionMath.MaxEntranceDelayMs, "High delay was not clamped.");
            Check(settings.Intensity == LayerTransitionMath.MinIntensity, "Negative intensity was not clamped.");

            settings.EntrancePreset = LayerEntranceAnimationPreset.SlideUp;
            settings.ExitPreset = LayerExitAnimationPreset.ZoomOut;
            settings.EntranceDurationMs = 600;
            settings.EntranceDelayMs = 150;
            settings.Intensity = 125;

            var options = new JsonSerializerOptions
            {
                TypeInfoResolver = AutoJsonPolymorphicRegistrationHelper.CreateJsonTypeInfoResolver()
            };
            var original = new FeatureInfo { Id = FeatureId, Settings = settings };
            var json = JsonSerializer.Serialize(original, options);
            var restored = JsonSerializer.Deserialize<FeatureInfo>(json, options);

            Check(restored?.Settings is LockScreenAnimationFeatureSettings roundTripped
                && roundTripped.EntrancePreset == LayerEntranceAnimationPreset.SlideUp
                && roundTripped.ExitPreset == LayerExitAnimationPreset.ZoomOut
                && roundTripped.EntranceDurationMs == 600
                && roundTripped.EntranceDelayMs == 150
                && roundTripped.Intensity == 125,
                "LockScreenAnimationFeatureSettings did not round-trip accurately through JSON.");
        });

        run("Default entrance fades scene in from transparent and zooms background and unconfigured layers identically", () =>
        {
            var clock = StartHost();
            var presenter = CreatePresenter(1000, 800);
            var layer = CreateLayer(presenter, new LayerSettings());
            presenter.Load();
            layer.Load();
            try
            {
                var wrapper = GetTransitionWrapper(layer);
                var layerVisual = ElementCompositionPreview.GetElementVisual(wrapper);
                var bgVisual = ElementCompositionPreview.GetElementVisual(presenter.BackgroundViewportElement);
                var sceneVisual = ElementCompositionPreview.GetElementVisual(presenter.SceneRootElement);

                presenter.PrepareEntranceAnimation();
                Check(presenter.SceneRootElement.Opacity == 0, "SceneRoot did not start hidden when prepared.");
                CheckNear(sceneVisual.EvaluateOpacity(), 0f, "SceneRoot visual did not start at opacity 0.");
                CheckNear(layerVisual.EvaluateScale().X, 1.08f, "Default layer entrance did not start at 1.08 scale.");
                CheckNear(bgVisual.EvaluateScale().X, 1.08f, "Background entrance did not match default layer 1.08 scale.");
                Check(wrapper.Opacity == 1 && layer.Opacity == 1, "Per-layer opacity must remain 1.");

                presenter.PlayEntranceAnimation();
                var batch = Compositor.LastScopedBatch!;
                Check(batch.IsEnded, "Entrance scoped batch was not ended.");

                clock.Advance(TimeSpan.FromMilliseconds(333));
                var midLayerScale = layerVisual.EvaluateScale().X;
                var midBgScale = bgVisual.EvaluateScale().X;
                var midSceneOpacity = sceneVisual.EvaluateOpacity();
                Check(midLayerScale > 1.0f && midLayerScale < 1.08f, $"Mid entrance layer scale out of range: {midLayerScale}");
                CheckNear(midBgScale, midLayerScale, "Background entrance curve/amplitude diverged from default layer.");
                Check(midSceneOpacity > 0f && midSceneOpacity < 1f, $"Mid entrance scene opacity out of range: {midSceneOpacity}");

                clock.Advance(TimeSpan.FromMilliseconds(334));
                CheckNear(layerVisual.EvaluateScale().X, 1.0f, "Layer did not settle to scale 1.0.");
                CheckNear(bgVisual.EvaluateScale().X, 1.0f, "Background did not settle to scale 1.0.");
                CheckNear(sceneVisual.EvaluateOpacity(), 1f, "SceneRoot did not fade in to 1.");

                batch.CompleteForTest();
                Check(presenter.SceneRootElement.Opacity == 1, "SceneRoot opacity did not settle at 1 after completion.");
            }
            finally
            {
                layer.Unload();
                presenter.Unload();
            }
        });

        run("Custom per-layer entrance presets and staggered delays animate independently with scene-level opacity", () =>
        {
            var clock = StartHost();
            var presenter = CreatePresenter(1000, 800);
            var slideLayerModel = new LayerSettings
            {
                Features =
                [
                    new FeatureInfo
                    {
                        Id = FeatureId,
                        Settings = new LockScreenAnimationFeatureSettings
                        {
                            EntrancePreset = LayerEntranceAnimationPreset.SlideUp,
                            EntranceDurationMs = 400,
                            EntranceDelayMs = 200,
                            Intensity = 100
                        }
                    }
                ]
            };
            var noneLayerModel = new LayerSettings
            {
                Features =
                [
                    new FeatureInfo
                    {
                        Id = FeatureId,
                        Settings = new LockScreenAnimationFeatureSettings
                        {
                            EntrancePreset = LayerEntranceAnimationPreset.None
                        }
                    }
                ]
            };

            var slideLayer = CreateLayer(presenter, slideLayerModel);
            var noneLayer = CreateLayer(presenter, noneLayerModel);
            presenter.Load();
            slideLayer.Load();
            noneLayer.Load();
            try
            {
                var slideVisual = ElementCompositionPreview.GetElementVisual(GetTransitionWrapper(slideLayer));
                var noneVisual = ElementCompositionPreview.GetElementVisual(GetTransitionWrapper(noneLayer));

                presenter.PlayEntranceAnimation();

                // During the 200ms delay, slideLayer stays at its start offset (+12% of 800 = +96).
                clock.Advance(TimeSpan.FromMilliseconds(150));
                CheckNear(slideVisual.EvaluateTranslation().Y, 96f, "Delayed entrance moved before DelayTime elapsed.");
                CheckNear(noneVisual.EvaluateTranslation().Y, 0f, "None entrance preset translated unexpectedly.");
                CheckNear(noneVisual.EvaluateScale().X, 1f, "None entrance preset scaled unexpectedly.");
                Check(slideLayer.Opacity == 1 && noneLayer.Opacity == 1, "Layer opacity must not be modified.");

                // Halfway through the 400ms duration (at t = 400ms, elapsed after delay = 200ms).
                clock.Advance(TimeSpan.FromMilliseconds(250));
                var midY = slideVisual.EvaluateTranslation().Y;
                Check(midY > 0f && midY < 96f, $"Delayed slide entrance did not interpolate after delay: {midY}");

                // Completed at t = 600ms.
                clock.Advance(TimeSpan.FromMilliseconds(200));
                CheckNear(slideVisual.EvaluateTranslation().Y, 0f, "Delayed slide entrance did not settle at 0.");
            }
            finally
            {
                noneLayer.Unload();
                slideLayer.Unload();
                presenter.Unload();
            }
        });

        run("Mixed default and custom exit presets scrub 1:1 with drag, rebound cleanly, and commit in 300 ms", () =>
        {
            var clock = StartHost();
            var presenter = CreatePresenter(1000, 800);
            var defaultLayer = CreateLayer(presenter, new LayerSettings());
            var zoomOutLayer = CreateLayer(presenter, new LayerSettings
            {
                Features =
                [
                    new FeatureInfo
                    {
                        Id = FeatureId,
                        Settings = new LockScreenAnimationFeatureSettings
                        {
                            ExitPreset = LayerExitAnimationPreset.ZoomOut,
                            Intensity = 100
                        }
                    }
                ]
            });
            var slideRightLayer = CreateLayer(presenter, new LayerSettings
            {
                Features =
                [
                    new FeatureInfo
                    {
                        Id = FeatureId,
                        Settings = new LockScreenAnimationFeatureSettings
                        {
                            ExitPreset = LayerExitAnimationPreset.SlideRight,
                            Intensity = 100
                        }
                    }
                ]
            });

            presenter.Load();
            defaultLayer.Load();
            zoomOutLayer.Load();
            slideRightLayer.Load();
            try
            {
                Check(presenter.HasCustomExitAnimation, "Scene did not detect custom exit animation.");
                var defaultVisual = ElementCompositionPreview.GetElementVisual(GetTransitionWrapper(defaultLayer));
                var zoomVisual = ElementCompositionPreview.GetElementVisual(GetTransitionWrapper(zoomOutLayer));
                var rightVisual = ElementCompositionPreview.GetElementVisual(GetTransitionWrapper(slideRightLayer));
                var bgVisual = ElementCompositionPreview.GetElementVisual(presenter.BackgroundViewportElement);

                // UnlockTravel = 800 / 4 = 200; dragging 100 DIP = 50% exit progress.
                presenter.SetUnlockDragOffset(100);
                Check(presenter.LayersTranslation.Y == 0, "LayersTransform.Y should stay 0 when per-layer exit animations are active.");
                CheckNear((float)presenter.LayersLayerElement.Opacity, 0.5f, "Scene layer opacity did not match 50% drag.");
                CheckNear((float)presenter.BackgroundViewportElement.Opacity, 0.5f, "Background opacity did not match 50% drag.");
                CheckNear(bgVisual.EvaluateTranslation().Y, 0f, "Background translated during exit.");
                CheckNear(bgVisual.EvaluateScale().X, 1f, "Background scaled during exit.");

                CheckNear(defaultVisual.EvaluateTranslation().Y, -100f, "Default layer did not follow upward drag 1:1.");
                CheckNear(zoomVisual.EvaluateTranslation().Y, 0f, "ZoomOut layer translated vertically during exit.");
                CheckNear(zoomVisual.EvaluateScale().X, 0.94f, "ZoomOut layer did not scale to 0.94 at 50% drag.");
                CheckNear(rightVisual.EvaluateTranslation().X, 125f, "SlideRight layer did not translate +12.5% width at 50% drag.");

                // Rebound back to rest.
                presenter.PlayUnlockReturnAnimation();
                Storyboard.LastCreated!.Advance(TimeSpan.FromMilliseconds(180));
                CheckNear(defaultVisual.EvaluateTranslation().Y, 0f, "Default layer did not rebound to 0.");
                CheckNear(zoomVisual.EvaluateScale().X, 1f, "ZoomOut layer did not rebound to scale 1.");
                CheckNear(rightVisual.EvaluateTranslation().X, 0f, "SlideRight layer did not rebound to 0.");

                // Commit unlock from 25% drag (50 DIP).
                presenter.SetUnlockDragOffset(50);
                var unlockTask = presenter.PlayUnlockAnimationAsync();
                var storyboard = Storyboard.LastCreated!;
                clock.Advance(TimeSpan.FromMilliseconds(300));
                storyboard.Advance(TimeSpan.FromMilliseconds(300));
                unlockTask.GetAwaiter().GetResult();

                CheckNear(defaultVisual.EvaluateTranslation().Y, -200f, "Default layer did not finish at -UnlockTravel.");
                CheckNear(zoomVisual.EvaluateScale().X, 0.88f, "ZoomOut layer did not finish at 0.88 scale.");
                CheckNear(rightVisual.EvaluateTranslation().X, 250f, "SlideRight layer did not finish at +25% width.");
                Check(presenter.LayersLayerElement.Opacity == 0 && presenter.BackgroundViewportElement.Opacity == 0,
                    "Scene opacity did not fade to 0 on unlock completion.");
            }
            finally
            {
                slideRightLayer.Unload();
                zoomOutLayer.Unload();
                defaultLayer.Unload();
                presenter.Unload();
            }
        });

        run("Interrupting entrance via drag or dismissal restores scene opacity immediately and disabling feature restores defaults", () =>
        {
            StartHost();
            var presenter = CreatePresenter(1000, 800);
            var featureInfo = new FeatureInfo
            {
                Id = FeatureId,
                Settings = new LockScreenAnimationFeatureSettings
                {
                    ExitPreset = LayerExitAnimationPreset.ZoomIn
                }
            };
            var layer = CreateLayer(presenter, new LayerSettings { Features = [featureInfo] });
            presenter.Load();
            layer.Load();
            try
            {
                Check(presenter.HasCustomExitAnimation, "Enabled custom exit feature was not active.");
                var sceneVisual = ElementCompositionPreview.GetElementVisual(presenter.SceneRootElement);
                presenter.PlayEntranceAnimation();
                CheckNear(sceneVisual.EvaluateOpacity(), 0f, "SceneRoot did not start fading in from 0.");

                // Drag interrupts entrance immediately.
                presenter.SetUnlockDragOffset(40);
                CheckNear(sceneVisual.EvaluateOpacity(), 1f,
                    "Dragging did not immediately restore SceneRoot opacity to 1.");
                presenter.ResetUnlockDrag();

                // Disabling the feature falls back to default exit (LayersTransform fast path).
                featureInfo.IsEnabled = false;
                Check(!presenter.HasCustomExitAnimation, "Disabling animation feature did not revert to default exit.");
                presenter.SetUnlockDragOffset(80);
                CheckNear((float)presenter.LayersTranslation.Y, -80f, "Fallback default exit did not use standard upward drag.");
            }
            finally
            {
                layer.Unload();
                presenter.Unload();
            }
        });

        run("Editing mode does not register transition decorators or play entrance animations", () =>
        {
            StartHost();
            var presenter = CreatePresenter(1000, 800);
            presenter.IsEditing = true;
            var layer = CreateLayer(presenter, new LayerSettings());
            layer.IsEditing = true;
            presenter.Load();
            layer.Load();
            try
            {
                Check(layer.Decorators.Elements.Count == 0, "Editing mode registered a transition decorator.");
                presenter.PrepareEntranceAnimation();
                presenter.PlayEntranceAnimation();
                Check(presenter.SceneRootElement.Opacity == 1,
                    "Editing mode modified SceneRoot opacity.");
            }
            finally
            {
                layer.Unload();
                presenter.Unload();
            }
        });
    }

    private static ManualClock StartHost()
    {
        var clock = new ManualClock();
        var host = new HostBuilder()
            .ConfigureServices(services =>
            {
                services.AddSingleton<TimeProvider>(clock);
                services.AddSingleton<FeatureRegistryService>();
                services.AddSingleton<IFeatureService, FeatureService>();
                services.AddFeature<LockScreenAnimationFeature, LockScreenAnimationSettingsControl>();
            })
            .Build();
        host.StartAsync().GetAwaiter().GetResult();
        IAppHost.Host = host;
        return clock;
    }

    private static ScenePresenter CreatePresenter(double width, double height)
    {
        var presenter = new ScenePresenter { Scene = new SceneSettings(), ActualWidth = width, ActualHeight = height };
        presenter.BackgroundViewportElement.Resize(width, height);
        return presenter;
    }

    private static LayerPresenter CreateLayer(ScenePresenter presenter, LayerSettings settings)
    {
        return new LayerPresenter
        {
            Layer = settings,
            TransitionHost = presenter.TransitionHost,
            ParallaxHost = presenter.ParallaxHost
        };
    }

    private static Border GetTransitionWrapper(LayerPresenter layer)
    {
        return layer.Decorators.Elements.OfType<Border>().First();
    }

    private static void CheckNear(float actual, float expected, string message, float tolerance = 0.01f)
    {
        if (MathF.Abs(actual - expected) > tolerance)
        {
            throw new Exception($"{message} (expected {expected}, got {actual})");
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new Exception(message);
        }
    }

    private sealed class ManualClock : TimeProvider
    {
        private long _timestamp = TimeSpan.FromSeconds(100).Ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _timestamp;

        public void Advance(TimeSpan delta) => _timestamp += delta.Ticks;
    }
}
