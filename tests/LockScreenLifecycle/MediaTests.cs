using System.Collections.Concurrent;
using System.ComponentModel;
using System.Reflection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;
using OhMyLockScreen.Core.Helpers;
using OhMyLockScreen.Core.Helpers.Serialization;
using OhMyLockScreen.Shared.Abstractions.Services.FeatureHost;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using OhMyLockScreen.Shared.Services.FeatureHost;
using OhMyLockScreen.Shared.Services.Scene;
using OhMyLockScreen.Services.FeatureHost;
using OhMyLockScreen.Services.Scene;
using OhMyLockScreen.Controls.Components;
using OhMyLockScreen.Models.Features.Visibility;
using OhMyLockScreen.Services.Features.Visibility;
using OhMyLockScreen.Shared.Abstractions.Services;
using OhMyLockScreen.Shared.Extensions.Registry;
using OhMyLockScreen.Shared.Extensions.Scene;
using OhMyLockScreen.Services.Rules;
using OhMyLockScreen.Models.Scene;
using OhMyLockScreen.Services.Media;
using OhMyLockScreen.Core;
using OhMyLockScreen.Shared.Abstractions.Services.Media;
using FluentIcons.Common;
using OhMyLockScreen.Shared.Controls.Scene;
using OhMyLockScreen.Shared.Controls.UI;
using Windows.UI.Xaml.Media;
using OhMyLockScreen.Shared.Helpers.UI;
using OhMyLockScreen.Shared.Models.Media;
using OhMyLockScreen.Shared.Models.Ruleset;
using OhMyLockScreen.Shared.Models.Scene;
using OhMyLockScreen.Shared.Services;
using Windows.Foundation;
using Windows.Storage;
using Windows.UI.Xaml;

internal static class MediaTests
{
    internal static void Run(Action<string, Action> run)
    {
        run("Media time projection respects rate, pause, nonzero starts and track bounds", () =>
        {
            var now = DateTimeOffset.UtcNow;
            var state = new MediaState
            {
                HasSession = true, IsPlaying = true, StartTime = TimeSpan.FromSeconds(10),
                EndTime = TimeSpan.FromSeconds(100), Position = TimeSpan.FromSeconds(20),
                LastUpdatedTime = now, PlaybackRate = 2
            };
            Check(state.GetPosition(now.AddSeconds(5)) == TimeSpan.FromSeconds(30), "Playback rate was ignored.");
            Check(state.GetText(MediaTextField.Position, now.AddSeconds(5)) == "0:20", "Elapsed time included the source start offset.");
            Check(state.GetText(MediaTextField.Remaining, now.AddSeconds(5)) == "1:10", "Remaining time was incorrect.");
            Check(state.GetPosition(now.AddHours(1)) == state.EndTime, "Projection escaped the track bounds.");
            Check((state with { IsPlaying = false }).GetPosition(now.AddHours(1)) == state.Position, "Paused progress advanced.");
            Check((state with { EndTime = TimeSpan.FromHours(2) }).GetText(MediaTextField.Duration, now) == "1:59:50", "Hour formatting failed.");
            Check(MediaState.Empty.GetText(MediaTextField.Position, now) == "", "No session showed a fabricated timestamp.");
            var liveStream = state with { EndTime = TimeSpan.Zero };
            Check(liveStream.GetText(MediaTextField.Position, now.AddSeconds(5)) == "0:20"
                && liveStream.GetText(MediaTextField.Duration, now) == "", "Unknown duration erased the live stream's elapsed time.");
        });

        run("An empty SMTC timeline hides time fields without suppressing metadata", () =>
        {
            var now = DateTimeOffset.UtcNow;
            var state = new MediaState
            {
                HasSession = true,
                IsPlaying = true,
                Title = "Song",
                LastUpdatedTime = DateTimeOffset.FromFileTime(0)
            };
            Check(state.GetPosition(now) == TimeSpan.Zero, "The WinRT epoch was treated as the playback start.");
            Check(state.GetText(MediaTextField.Position, now) == ""
                && state.GetText(MediaTextField.Duration, now) == ""
                && state.GetText(MediaTextField.Remaining, now) == "", "An empty timeline displayed a timestamp.");
            Check(state.GetText(MediaTextField.Title, now) == "Song", "An empty timeline hid metadata.");

            var track = state with { EndTime = TimeSpan.FromMinutes(3) };
            Check(track.GetText(MediaTextField.Position, now) == "0:00"
                && track.GetText(MediaTextField.Duration, now) == "3:00", "A read-only track jumped to its end or disappeared.");
        });

        run("Media theme extraction ignores transparency, retains raw colors and has a neutral fallback", () =>
        {
            Check(MediaThemeColor.Extract([0, 0, 255, 0, 200, 80, 10, 255, 201, 81, 11, 255]) == 0xFF0A50C8,
                "The extracted color was darkened or dominated by transparent pixels.");
            Check(MediaThemeColor.Extract([10, 20, 30, 0]) == 0xFF606060, "Transparent covers had no safe fallback.");
            Check(MediaThemeColor.Extract([]) == 0xFF606060, "Empty covers had no safe fallback.");
        });

        run("CoverImageCanvasLayout clamps oversized dimensions, accounts for DPI and device max bitmap size, and sanitizes edge cases", () =>
        {
            // Normal sizes stay unchanged.
            var normal = CoverImageCanvasLayout.ClampCanvasSize(new Size(511, 200), 96, 16384);
            Check(normal.Width == 511 && normal.Height == 200, "Normal cover dimensions were altered.");

            // Production crash repro (OMLS-T): 198 x 99998 on a 16384px max bitmap device.
            var tall = CoverImageCanvasLayout.ClampCanvasSize(new Size(198, 99998), 96, 16384);
            Check(tall.Width == 198 && tall.Height == 16383 && Math.Ceiling(tall.Height * 96.0 / 96.0) <= 16384,
                $"Oversized height was not clamped safely: {tall}.");

            var wide = CoverImageCanvasLayout.ClampCanvasSize(new Size(99998, 198), 96, 16384);
            Check(wide.Width == 16383 && wide.Height == 198 && Math.Ceiling(wide.Width * 96.0 / 96.0) <= 16384,
                $"Oversized width was not clamped safely: {wide}.");

            // High DPI scales down the maximum DIP size so physical pixels never exceed device limits.
            foreach (var dpi in new[] { 96.0, 120.0, 144.0, 168.0, 192.0, 240.0, 288.0 })
            {
                foreach (var maxPixels in new[] { 2048, 4096, 8192, 16384 })
                {
                    var clamped = CoverImageCanvasLayout.ClampCanvasSize(new Size(99998, 99998), dpi, maxPixels);
                    var pixelWidth = Math.Ceiling(clamped.Width * dpi / 96.0);
                    var pixelHeight = Math.Ceiling(clamped.Height * dpi / 96.0);
                    Check(clamped.Width > 0 && clamped.Height > 0 && pixelWidth <= maxPixels && pixelHeight <= maxPixels,
                        $"DPI {dpi} / maxPixels {maxPixels} exceeded pixel limit: {clamped} -> {pixelWidth}x{pixelHeight}.");
                }
            }

            // Uninitialized device (maxPixels <= 0) falls back to conservative default limit.
            var beforeDevice = CoverImageCanvasLayout.ClampCanvasSize(new Size(10000, 10000), 192, 0);
            Check(Math.Ceiling(beforeDevice.Width * 192.0 / 96.0) <= CoverImageCanvasLayout.DefaultMaxBitmapSizeInPixels
                && Math.Ceiling(beforeDevice.Height * 192.0 / 96.0) <= CoverImageCanvasLayout.DefaultMaxBitmapSizeInPixels,
                $"Uninitialized device fallback exceeded default pixel cap: {beforeDevice}.");

            // Zero, negative, NaN, and Infinity inputs never produce invalid or unbounded sizes.
            var zeros = CoverImageCanvasLayout.ClampCanvasSize(new Size(0, -42), 96, 16384);
            Check(zeros.Width == 0 && zeros.Height == 0, $"Zero/negative sizes were not sanitized: {zeros}.");

            var nanAndNegInf = CoverImageCanvasLayout.ClampCanvasSize(double.NaN, double.NegativeInfinity, 96, 16384);
            Check(nanAndNegInf.Width == 0 && nanAndNegInf.Height == 0, $"NaN/-Infinity were not sanitized: {nanAndNegInf}.");

            var posInf = CoverImageCanvasLayout.ClampCanvasSize(double.PositiveInfinity, double.PositiveInfinity, 144, 16384);
            Check(double.IsFinite(posInf.Width) && double.IsFinite(posInf.Height)
                && Math.Ceiling(posInf.Width * 144.0 / 96.0) <= 16384
                && Math.Ceiling(posInf.Height * 144.0 / 96.0) <= 16384,
                $"+Infinity was not clamped safely: {posInf}.");

            // Invalid DPI falls back to 96 DPI instead of producing NaN or Infinity.
            foreach (var badDpi in new[] { 0.0, -96.0, double.NaN, double.PositiveInfinity, double.NegativeInfinity })
            {
                var safe = CoverImageCanvasLayout.ClampCanvasSize(new Size(198, 99998), badDpi, 16384);
                Check(safe.Width == 198 && safe.Height == 16383, $"Invalid DPI {badDpi} produced unexpected size: {safe}.");
            }

            // MeasureDesiredSize preserves intrinsic aspect ratio for normal covers and clamps extreme ratios.
            var intrinsic = CoverImageCanvasLayout.MeasureDesiredSize(
                new Size(100, double.PositiveInfinity), coverWidth: 500, coverHeight: 250, dpi: 96, maxBitmapSizeInPixels: 16384);
            Check(intrinsic.Width == 100 && intrinsic.Height == 50, $"Intrinsic aspect ratio measurement broke: {intrinsic}.");

            var bothUnbounded = CoverImageCanvasLayout.MeasureDesiredSize(
                new Size(double.PositiveInfinity, double.PositiveInfinity), coverWidth: 300, coverHeight: 300, dpi: 96, maxBitmapSizeInPixels: 16384);
            Check(bothUnbounded.Width == 300 && bothUnbounded.Height == 300, $"Unbounded cover size broke: {bothUnbounded}.");

            var extremeRatio = CoverImageCanvasLayout.MeasureDesiredSize(
                new Size(1000, double.PositiveInfinity), coverWidth: 1, coverHeight: 500, dpi: 192, maxBitmapSizeInPixels: 16384);
            Check(extremeRatio.Width == 1000 && Math.Ceiling(extremeRatio.Height * 192.0 / 96.0) <= 16384,
                $"Extreme aspect ratio measurement was not clamped: {extremeRatio}.");
        });

        run("Presenter mirrors only the current component and restores visibility on editing and unload", () =>
        {
            var ruleSatisfied = true;
            IAppHost.Host = new HostBuilder().ConfigureServices(services =>
            {
                services.AddLogging();
                services.AddSingleton<IRulesetService, RulesetService>();
                services.AddRule("hidden", onHandle: _ => ruleSatisfied);
                services.AddSingleton<FeatureRegistryService>();
                services.AddSingleton<IFeatureService, FeatureService>();
            }).Build();
            var service = new ObservableMediaService();
            var first = CreateComponent(service);
            var presenter = new ComponentPresenter();
            presenter.Load();
            presenter.Content = first;
            Check(presenter.Visibility == Visibility.Collapsed, "The component's initial visibility was ignored.");
            presenter.IsEditing = true;
            Check(presenter.Visibility == Visibility.Visible && presenter.IsHiddenInEditor && first.IsEditing,
                "Editing should mask the empty session, not collapse its placeholder.");
            first.Load();
            first.Settings.HideWhenNoMedia = false;
            Check(!presenter.IsHiddenInEditor && first.Placeholder, "Placeholder alone must not cause stripes.");
            var rules = IAppHost.GetRequiredService<IRulesetService>();
            using var rule = new HideByRulesFeature(rules);
            var settings = new HideByRulesSettings();
            settings.Ruleset.Groups[0].Rules[0].Id = "hidden";
            rule.SetSettings(settings);
            rule.Attach(presenter);
            Check(presenter.IsHiddenInEditor, "Satisfied rule did not mask a visible component while editing.");
            var secondOwner = new object();
            presenter.SetVisibilitySuppressed(secondOwner, true);
            ruleSatisfied = false;
            rules.NotifyStatusChanged();
            presenter.Dispatcher.Drain();
            Check(presenter.IsHiddenInEditor, "Releasing one hide request cleared the other.");
            first.Settings.HideWhenNoMedia = true;
            presenter.SetVisibilitySuppressed(secondOwner, false);
            Check(presenter.IsHiddenInEditor, "Clearing a rule overrode the component's hidden intent.");
            service.State = new MediaState { HasSession = true };
            Check(!presenter.IsHiddenInEditor && !first.Placeholder, "Starting a session retained stripes.");
            service.State = MediaState.Empty;
            Check(presenter.IsHiddenInEditor && first.Placeholder, "Ending the session did not restore masked placeholder.");
            presenter.IsEditing = false;
            Check(presenter.Visibility == Visibility.Collapsed, "Preview did not restore synchronization.");
            var second = CreateComponent(new ObservableMediaService { State = new MediaState { HasSession = true } });
            presenter.IsEditing = true;
            presenter.Content = second;
            first.Settings.HideWhenNoMedia = false;
            Check(!presenter.IsHiddenInEditor, "Replacement inherited the old component mask.");
            presenter.IsEditing = false;
            Check(presenter.Visibility == Visibility.Visible, "Replacement retained the old component's visibility.");
            first.Visibility = Visibility.Visible;
            first.Visibility = Visibility.Collapsed;
            Check(presenter.Visibility == Visibility.Visible, "An old component still controlled the presenter.");
            first.Unload();
            presenter.Unload();
            Check(ReferenceEquals(presenter.ReadLocalValue(UIElement.VisibilityProperty), DependencyProperty.UnsetValue), "Unloading left a local visibility override.");
        });

        run("Manual component visibility overrides rulesets and runtime hiding in both editor and runtime", () =>
        {
            var ruleSatisfied = true;
            IAppHost.Host = new HostBuilder().ConfigureServices(services =>
            {
                services.AddLogging();
                services.AddSingleton<IRulesetService, RulesetService>();
                services.AddRule("hidden", onHandle: _ => ruleSatisfied);
                services.AddSingleton<FeatureRegistryService>();
                services.AddSingleton<IFeatureService, FeatureService>();
                services.AddSingleton<IComponentsService, ComponentsService>();
                services.AddComponent<TextComponent>();
            }).Build();

            var service = new ObservableMediaService();
            var component = CreateComponent(service);
            var settings = new ComponentSettings { IsVisible = true };
            var presenter = new ComponentPresenter { Settings = settings };
            presenter.Load();
            presenter.Content = component;
            presenter.IsEditing = true;

            var rules = IAppHost.GetRequiredService<IRulesetService>();
            using var rule = new HideByRulesFeature(rules);
            var ruleSettings = new HideByRulesSettings();
            ruleSettings.Ruleset.Groups[0].Rules[0].Id = "hidden";
            rule.SetSettings(ruleSettings);
            rule.Attach(presenter);
            Check(presenter.Visibility == Visibility.Visible && presenter.IsHiddenInEditor,
                "Rule did not trigger initial editor stripe mask.");

            // Manual hide beats satisfied rule and component runtime hidden in editor.
            settings.IsVisible = false;
            Check(presenter.Visibility == Visibility.Collapsed && !presenter.IsHiddenInEditor,
                "Manual hide did not collapse component or clear editor stripes.");

            // Changing rule while manually hidden does not bring component back in editor.
            ruleSatisfied = false;
            rules.NotifyStatusChanged();
            presenter.Dispatcher.Drain();
            Check(presenter.Visibility == Visibility.Collapsed && !presenter.IsHiddenInEditor,
                "Rule update surfaced a manually hidden component in editor.");

            // Restoring IsVisible surfaces component and re-evaluates rules/runtime hiding.
            ruleSatisfied = true;
            rules.NotifyStatusChanged();
            presenter.Dispatcher.Drain();
            settings.IsVisible = true;
            Check(presenter.Visibility == Visibility.Visible && presenter.IsHiddenInEditor,
                "Restoring visibility did not restore stripe mask for active rule/runtime hiding.");

            // Runtime preview respects manual hide even when rule and media session want Visible.
            ruleSatisfied = false;
            rules.NotifyStatusChanged();
            presenter.Dispatcher.Drain();
            service.State = new MediaState { HasSession = true };
            presenter.IsEditing = false;
            Check(presenter.Visibility == Visibility.Visible, "Preview did not show unhidden visible component.");
            settings.IsVisible = false;
            Check(presenter.Visibility == Visibility.Collapsed, "Manual hide did not collapse runtime preview.");
            settings.IsVisible = true;
            Check(presenter.Visibility == Visibility.Visible, "Restoring visibility did not show runtime preview.");

            // ComponentSettings without ComponentBase content still honors IsVisible.
            presenter.Content = null;
            settings.IsVisible = false;
            Check(presenter.Visibility == Visibility.Collapsed, "Manual hide without ComponentBase content did not collapse.");

            presenter.Unload();
            Check(ReferenceEquals(presenter.ReadLocalValue(UIElement.VisibilityProperty), DependencyProperty.UnsetValue),
                "Unloading left a local visibility override after manual visibility test.");
        });

        run("Media components recover while hidden and editor placeholders stay local to each view", () =>
        {
            var service = new ObservableMediaService();
            var firstWindow = Window.Current;
            var live = CreateComponent(service);
            live.Load();
            Check(live.Visibility == Visibility.Collapsed, "An empty session did not hide the live component.");
            var editorWindow = new Window();
            Window.Current = editorWindow;
            var editor = CreateComponent(service);
            editor.IsEditing = true;
            editor.Load();
            Check(editor.Visibility == Visibility.Visible && editor.Placeholder && editor.Current.Title == "Preview",
                "Editor did not select its placeholder.");
            Check(!service.State.HasSession && live.Visibility == Visibility.Collapsed, "Editor placeholder contaminated the singleton.");
            service.State = new MediaState { HasSession = true, Title = "Paused", IsPlaying = false };
            Check(editor.Current.Title == "Paused" && !editor.Placeholder, "An editor ignored the live session.");
            Window.Current = firstWindow;
            live.Dispatcher.Drain();
            Check(live.Visibility == Visibility.Visible && live.Current.Title == "Paused", "A hidden component did not recover or pause hid it.");
            service.State = MediaState.Empty;
            live.Settings.HideWhenNoMedia = false;
            Check(live.Visibility == Visibility.Visible && !live.Current.HasSession, "Disabling hiding fabricated media data.");
            Window.Current = editorWindow;
            editor.Dispatcher.Drain();
            editor.IsEditing = false;
            Check(editor.Visibility == Visibility.Collapsed && !editor.Placeholder, "Fullscreen preview retained editor fallback.");
            editor.IsEditing = true;
            editor.Unload();
            service.State = new MediaState { HasSession = true, Title = "After unload" };
            Check(editor.Current.Title == "Preview", "An unloaded component still refreshed.");
            Window.Current = firstWindow;
            live.Dispatcher.Drain();
            live.Unload();
        });

        run("Shared media settings refresh on each owning view and discard queued updates after unload", () =>
        {
            var service = new ObservableMediaService();
            var settings = new MediaTextComponentSettings();
            var firstWindow = Window.Current;
            var first = CreateComponent(service);
            first.SetSettings(settings);
            first.Load();
            var secondWindow = new Window();
            Window.Current = secondWindow;
            var second = CreateComponent(service);
            second.SetSettings(settings);
            second.Load();
            Window.Current = firstWindow;
            settings.HideWhenNoMedia = false;
            Check(first.Visibility == Visibility.Visible && second.Visibility == Visibility.Collapsed,
                "A shared setting wrote to another view synchronously.");
            Window.Current = secondWindow;
            second.Dispatcher.Drain();
            Check(second.Visibility == Visibility.Visible, "A shared setting never reached the second view.");
            settings.HideWhenNoMedia = true;
            Window.Current = firstWindow;
            first.Unload();
            first.Dispatcher.Drain();
            Check(first.Visibility == Visibility.Visible, "An unloaded component applied queued UI updates.");
            Window.Current = secondWindow;
            second.Unload();
        });

        run("Media settings round trip with independent part options and default hiding", () =>
        {
            AutoJsonPolymorphicRegistrationHelper.DiscoverAndRegisterForAssembly(typeof(SceneSettings).Assembly);
            AutoJsonPolymorphicRegistrationHelper.DiscoverAndRegisterForCurrentAssembly();
            var root = new ComponentSettings
            {
                Id = ContainerComponent.Id,
                Settings = new ContainerComponentSettings
                {
                    Children =
                    [
                        new() { Id = MediaComponent.Id, Settings = new MediaComponentSettings { Variant = MediaVariant.ImmersiveFull } },
                        new() { Id = MediaTextComponent.Id, Settings = new MediaTextComponentSettings { Field = MediaTextField.Remaining } },
                        new() { Id = MediaControllerComponent.Id, Settings = new MediaControllerComponentSettings { Action = MediaAction.Next } },
                        new() { Id = MediaCoverComponent.Id, Settings = new MediaCoverComponentSettings { ShowSideDim = false } },
                        new() { Id = MediaProgressComponent.Id, Settings = new MediaProgressComponentSettings { HideWhenNoMedia = false } }
                    ]
                }
            };
            var path = Path.Combine(ApplicationData.Current.LocalFolder.Path, "media.json");
            ConfigureFileHelper.SaveConfig(path, root, true);
            var restored = ConfigureFileHelper.LoadConfigUnWrapped<ComponentSettings>(path).GetSettings<ContainerComponentSettings>().Children;
            Check(restored[0].GetSettings<MediaComponentSettings>().Variant == MediaVariant.ImmersiveFull, "Variant did not persist.");
            Check(restored[1].GetSettings<MediaTextComponentSettings>().Field == MediaTextField.Remaining, "Text field did not persist.");
            Check(restored[2].GetSettings<MediaControllerComponentSettings>().Action == MediaAction.Next, "Button action did not persist.");
            Check(!restored[3].GetSettings<MediaCoverComponentSettings>().ShowSideDim, "Cover option did not persist.");
            Check(!restored[4].GetSettings<MediaProgressComponentSettings>().HideWhenNoMedia, "Hide option did not persist.");
            Check(new MediaComponentSettings().HideWhenNoMedia && new MediaCoverComponentSettings().HideWhenNoMedia,
                "New media settings did not default to hiding.");
            Check(!File.ReadAllText(path).Contains("IsEditing"), "Editing context leaked into settings.");
        });

        run("ViewFluentIcon creates independent per-instance FontFamily objects and lockscreen components avoid raw FluentIcon", () =>
        {
            var iconFontProperty = typeof(ViewFluentIcon).GetProperty("IconFont", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var first = new ViewFluentIcon { Icon = Icon.MusicNote1, IconSize = IconSize.Resizable };
            var second = new ViewFluentIcon { Icon = Icon.MusicNote1, IconSize = IconSize.Resizable };
            var firstFont = (FontFamily)iconFontProperty.GetValue(first)!;
            var secondFont = (FontFamily)iconFontProperty.GetValue(second)!;
            Check(!ReferenceEquals(firstFont, secondFont), "ViewFluentIcon shared a FontFamily instance across icons.");
            Check(firstFont.Source == "ms-appx:///FluentIcons.Uwp/Assets/FluentSystemIcons-Size20.otf#Fluent System Icons Size20",
                $"Unexpected default ViewFluentIcon font: {firstFont.Source}");

            first.IconVariant = IconVariant.Light;
            var lightFont = (FontFamily)iconFontProperty.GetValue(first)!;
            Check(!ReferenceEquals(firstFont, lightFont)
                && lightFont.Source == "ms-appx:///FluentIcons.Uwp/Assets/FluentSystemIcons-Size32.otf#Fluent System Icons Size32",
                $"Unexpected light ViewFluentIcon font: {lightFont.Source}");

            first.IconSize = IconSize.Size24;
            var sizedFont = (FontFamily)iconFontProperty.GetValue(first)!;
            Check(sizedFont.Source == "ms-appx:///FluentIcons.Uwp/Assets/FluentSystemIcons-Size24.otf#Fluent System Icons Size24",
                $"Unexpected sized ViewFluentIcon font: {sizedFont.Source}");

            var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
            var mediaComponentSource = File.ReadAllText(Path.Combine(repoRoot, "OhMyLockScreen", "Controls", "Components", "MediaComponent.cs"));
            Check(mediaComponentSource.Contains("new ViewFluentIcon", StringComparison.Ordinal)
                && !mediaComponentSource.Contains("FluentIcons.Uwp.FluentIcon", StringComparison.Ordinal),
                "MediaComponent must use ViewFluentIcon instead of raw FluentIcons.Uwp.FluentIcon.");

            string[] lockscreenControlDirs =
            [
                Path.Combine(repoRoot, "OhMyLockScreen", "Controls", "Components"),
                Path.Combine(repoRoot, "OhMyLockScreen.Shared", "Controls", "Media"),
                Path.Combine(repoRoot, "OhMyLockScreen.Shared", "Controls", "Weather"),
                Path.Combine(repoRoot, "OhMyLockScreen.Shared", "Controls", "Scene")
            ];
            foreach (var dir in lockscreenControlDirs)
            {
                foreach (var file in Directory.EnumerateFiles(dir, "*.*", SearchOption.AllDirectories))
                {
                    var name = Path.GetFileName(file);
                    if (name.Contains("SettingsControl", StringComparison.Ordinal)
                        || name.Contains("Drawer", StringComparison.Ordinal)
                        || (!file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && !file.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase)))
                    {
                        continue;
                    }

                    var content = File.ReadAllText(file);
                    Check(!content.Contains("FluentIcons.Uwp", StringComparison.Ordinal),
                        $"Lockscreen control {Path.GetRelativePath(repoRoot, file)} must not reference FluentIcons.Uwp directly; use ViewFluentIcon.");
                }
            }
        });
    }

    internal static async Task RunAsync(Func<string, Func<Task>, Task> run)
    {
        await run("Media session rule stays satisfied while paused and clears when the session ends", async () =>
        {
            var factory = typeof(OhMyLockScreen.App).GetMethod("CreateHost", BindingFlags.Static | BindingFlags.NonPublic)!;
            using var host = (IHost)factory.Invoke(null, null)!;
            var rules = host.Services.GetRequiredService<IRulesetService>();
            var media = new ObservableMediaService();
            var builtins = ActivatorUtilities.CreateInstance<BuiltinRules>(host.Services, media);
            await builtins.StartAsync(CancellationToken.None);

            var session = new Ruleset();
            session.Groups[0].Rules[0].Id = BuiltinRules.HasSessionId;
            var playing = new Ruleset();
            playing.Groups[0].Rules[0].Id = BuiltinRules.PlayingId;
            var dispatcher = Window.Current.Dispatcher;
            var results = new List<bool>();
            using var observation = new RulesetObservation(rules, session, dispatcher, results.Add);
            media.State = new MediaState { HasSession = true, IsPlaying = true, PlaybackStatus = MediaPlaybackStatus.Playing };
            dispatcher.Drain();
            Check(rules.IsRulesetSatisfied(playing), "Playback should match while playing.");
            media.State = media.State with { IsPlaying = false, PlaybackStatus = MediaPlaybackStatus.Paused };
            dispatcher.Drain();
            Check(!rules.IsRulesetSatisfied(playing), "Playback should not match a paused session.");
            media.State = MediaState.Empty;
            dispatcher.Drain();
            Check(results.SequenceEqual([false, true, true, false]), "Session rule did not track real session changes.");
            await builtins.StopAsync(CancellationToken.None);
        });

        await run("Media service publishes projected timeline snapshots and releases its shared timer", async () =>
        {
            var clock = new MediaClock();
            var source = new SessionSource
            {
                Current = new MediaState
                {
                    HasSession = true,
                    IsPlaying = true,
                    Position = TimeSpan.FromSeconds(14),
                    EndTime = TimeSpan.FromSeconds(239),
                    LastUpdatedTime = clock.GetUtcNow()
                }
            };
            using var service = new MediaStateService(source, clock, NullLogger<MediaStateService>.Instance);
            await service.StartAsync(default);
            await service.WaitForInitializationAsync();
            var first = service.State;
            clock.Advance(TimeSpan.FromSeconds(3));
            Check(!ReferenceEquals(first, service.State) && service.State.Position == TimeSpan.FromSeconds(17),
                "A timer tick failed to publish a new bindable timeline snapshot.");
            service.Dispose();
            var final = service.State;
            clock.Advance(TimeSpan.FromSeconds(3));
            Check(ReferenceEquals(final, service.State) && clock.TimerDisposed, "A disposed timer still published media state.");
        });

        await run("Media timer waits for a real timeline and resumes when it arrives", async () =>
        {
            var clock = new MediaClock();
            var source = new SessionSource
            {
                Current = new MediaState
                {
                    HasSession = true,
                    IsPlaying = true,
                    LastUpdatedTime = DateTimeOffset.FromFileTime(0)
                }
            };
            using var service = new MediaStateService(source, clock, NullLogger<MediaStateService>.Instance);
            await service.StartAsync(default);
            await service.WaitForInitializationAsync();
            clock.Advance(TimeSpan.FromSeconds(1));
            clock.Advance(TimeSpan.FromSeconds(1));
            Check(service.State == source.Current, "The timer invented a timestamp for an empty session timeline.");

            source.Current = source.Current with { EndTime = TimeSpan.FromMinutes(3), LastUpdatedTime = clock.GetUtcNow() };
            source.Notify();
            await UntilAsync(() => service.State.HasTimeline);
            clock.Advance(TimeSpan.FromSeconds(2));
            Check(service.State.GetText(MediaTextField.Position, clock.GetUtcNow()) == "0:02", "Progress did not resume.");
        });

        await run("Media service rejects old asynchronous reads after a newer track completes", async () =>
        {
            var source = new SessionSource();
            using var service = CreateService(source);
            await service.StartAsync(default);
            await service.WaitForInitializationAsync();
            var oldRead = new TaskCompletionSource<MediaState>(TaskCreationOptions.RunContinuationsAsynchronously);
            var newRead = new TaskCompletionSource<MediaState>(TaskCreationOptions.RunContinuationsAsynchronously);
            source.Reads.Enqueue(() => oldRead.Task);
            source.Notify();
            await UntilAsync(() => source.ReadCount == 2);
            source.Reads.Enqueue(() => newRead.Task);
            source.Notify();
            await UntilAsync(() => source.ReadCount == 3);
            newRead.SetResult(new MediaState { HasSession = true, Title = "New", ThemeColor = 0xFFFF0000 });
            await UntilAsync(() => service.State.Title == "New");
            oldRead.SetResult(new MediaState { HasSession = true, Title = "Old", ThemeColor = 0xFF0000FF });
            await Task.Delay(30);
            Check(service.State.Title == "New" && service.State.ThemeColor == 0xFFFF0000, "A stale read replaced the current track.");
            source.Current = MediaState.Empty;
            source.Notify();
            await UntilAsync(() => !service.State.HasSession);
            service.Dispose();
            Check(source.Disposed, "Stopping the service retained Windows subscriptions.");
        });

        await run("Media service gates controls, clamps seeks and recovers after failed operations", async () =>
        {
            var source = new SessionSource
            {
                Current = new MediaState
                {
                    HasSession = true, CanPlayPause = true, CanSeek = true,
                    MinSeekTime = TimeSpan.FromSeconds(5), MaxSeekTime = TimeSpan.FromSeconds(15)
                }
            };
            using var service = CreateService(source);
            await service.StartAsync(default);
            await service.WaitForInitializationAsync();
            Check(!await service.ExecuteAsync(MediaAction.Next) && source.Operations == 0, "An unsupported action reached Windows.");
            Check(await service.ExecuteAsync(MediaAction.PlayPause) && source.Operations == 1, "Supported playback control failed.");
            await service.SeekAsync(TimeSpan.FromDays(1));
            Check(source.LastSeek == TimeSpan.FromSeconds(15), "Seek escaped the upper bound.");
            await service.SeekAsync(TimeSpan.FromSeconds(-1));
            Check(source.LastSeek == TimeSpan.FromSeconds(5), "Seek escaped the lower bound.");
            source.FailOperation = true;
            Check(!await service.ExecuteAsync(MediaAction.PlayPause) && service.State.HasSession, "Operation failure escaped or erased the current session.");
        });

        await run("Media service initializes in the background and reports empty state beforehand", async () =>
        {
            var startGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var source = new SessionSource
            {
                StartTask = startGate.Task,
                Current = new MediaState
                {
                    HasSession = true,
                    IsPlaying = true,
                    Title = "Delayed Track",
                    CanPlayPause = true,
                    CanSeek = true,
                    MinSeekTime = TimeSpan.Zero,
                    MaxSeekTime = TimeSpan.FromSeconds(60)
                }
            };
            using var service = CreateService(source);
            var stateNotified = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            service.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(IMediaStateService.State))
                {
                    stateNotified.TrySetResult();
                }
            };

            var startTask = service.StartAsync(default);
            Check(startTask.IsCompletedSuccessfully, "StartAsync should return immediately without waiting for media session initialization.");
            Check(!service.State.HasSession && ReferenceEquals(service.State, MediaState.Empty),
                "State should default to empty before background initialization completes.");
            Check(!await service.ExecuteAsync(MediaAction.PlayPause) && source.Operations == 0,
                "ExecuteAsync should return false before background initialization completes.");
            Check(!await service.SeekAsync(TimeSpan.FromSeconds(10)) && source.Operations == 0,
                "SeekAsync should return false before background initialization completes.");

            startGate.SetResult();
            await stateNotified.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await service.WaitForInitializationAsync();
            Check(service.State.HasSession && service.State.Title == "Delayed Track",
                "Background initialization should publish the active media session once ready.");
        });
    }

    private static MediaStateService CreateService(SessionSource source) => new(source, TimeProvider.System, NullLogger<MediaStateService>.Instance);

    private static ProbeComponent CreateComponent(IMediaStateService service)
    {
        var component = new ProbeComponent(service);
        component.SetSettings(new MediaTextComponentSettings());
        return component;
    }

    private static async Task UntilAsync(Func<bool> predicate)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!predicate())
        {
            await Task.Delay(5, timeout.Token);
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private sealed class ProbeComponent(IMediaStateService service) : MediaComponentBase<MediaTextComponentSettings>(service)
    {
        public MediaState Current { get; private set; } = MediaState.Empty;
        public bool Placeholder { get; private set; }
        protected override void UpdateMedia()
        {
            Current = State;
            Placeholder = IsPlaceholder;
        }
    }

    private sealed class ObservableMediaService : IMediaStateService
    {
        private MediaState _state = MediaState.Empty;
        public MediaState State
        {
            get => _state;
            set { _state = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(State))); }
        }
        public MediaState Placeholder { get; } = new() { HasSession = true, Title = "Preview" };
        public event PropertyChangedEventHandler? PropertyChanged;
        public Task<bool> ExecuteAsync(MediaAction action, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> SeekAsync(TimeSpan position, CancellationToken cancellationToken = default) => Task.FromResult(false);
    }

    private sealed class SessionSource : IMediaSessionSource
    {
        public MediaState Current { get; set; } = MediaState.Empty;
        public ConcurrentQueue<Func<Task<MediaState>>> Reads { get; } = new();
        private int _readCount;
        public int ReadCount => Volatile.Read(ref _readCount);
        public int Operations { get; private set; }
        public TimeSpan LastSeek { get; private set; }
        public bool FailOperation { get; set; }
        public bool Disposed { get; private set; }
        public Task? StartTask { get; set; }
        public event EventHandler? Changed;
        public void Notify() => Changed?.Invoke(this, EventArgs.Empty);
        public Task StartAsync(CancellationToken cancellationToken) => StartTask ?? Task.CompletedTask;
        public Task<MediaState> ReadPlaceholderAsync(CancellationToken cancellationToken) => Task.FromResult(MediaState.Empty);
        public Task<MediaState> ReadAsync(CancellationToken cancellationToken)
        {
            var read = Reads.TryDequeue(out var next) ? next() : Task.FromResult(Current);
            Interlocked.Increment(ref _readCount);
            return read;
        }
        public Task<bool> ExecuteAsync(MediaAction action, CancellationToken cancellationToken)
        {
            Operations++;
            return FailOperation ? Task.FromException<bool>(new InvalidOperationException("Simulated Windows failure")) : Task.FromResult(true);
        }
        public Task<bool> SeekAsync(TimeSpan position, CancellationToken cancellationToken)
        {
            LastSeek = position;
            return Task.FromResult(true);
        }
        public void Dispose() => Disposed = true;
    }

    private sealed class MediaClock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;
        private MediaTimer? _timer;
        public bool TimerDisposed => _timer?.Disposed == true;
        public override DateTimeOffset GetUtcNow() => _now;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
            => _timer = new MediaTimer(callback, state);
        public void Advance(TimeSpan elapsed)
        {
            _now += elapsed;
            _timer?.Tick();
        }

        private sealed class MediaTimer(TimerCallback callback, object? state) : ITimer
        {
            public bool Disposed { get; private set; }
            public bool Change(TimeSpan dueTime, TimeSpan period) => !Disposed;
            public void Tick()
            {
                if (!Disposed)
                {
                    callback(state);
                }
            }
            public void Dispose() => Disposed = true;
            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
