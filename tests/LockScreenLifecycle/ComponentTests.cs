using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OhMyLockScreen.Core.Helpers;
using OhMyLockScreen.Core.Helpers.Serialization;
using OhMyLockScreen.Controls.Components;
using OhMyLockScreen.Models.Features.Layout;
using OhMyLockScreen.Models.Scene;
using OhMyLockScreen.Services.FeatureHost;
using OhMyLockScreen.Services.Scene;
using OhMyLockScreen.Core;
using OhMyLockScreen.Shared.Abstractions.Controls.Scene;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using OhMyLockScreen.Shared.Abstractions.Services.FeatureHost;
using OhMyLockScreen.Shared.Attributes.Scene;
using OhMyLockScreen.Core.Attributes.Serialization;
using OhMyLockScreen.Shared.Controls.Scene;
using OhMyLockScreen.Shared.Extensions.Scene;
using OhMyLockScreen.Shared.Models.Scene;
using OhMyLockScreen.Shared.Services.Scene;
using OhMyLockScreen.Shared.Services.FeatureHost;
using Windows.Storage;
using Windows.UI.Composition;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Data;
using Windows.UI.Xaml.Hosting;

internal static class ComponentTests
{
    internal static void Run(Action<string, Action> run)
    {
        ComponentDefaultFeaturesTests.Run(run);
        CountdownTests.Run(run);
        run("Scene components fade once after loading and ignore replaced content", () =>
        {
            CreateHost();
            var scene = new ScenePresenter();
            var presenter = new ComponentPresenter { VisualParent = scene, Opacity = 0.4 };
            presenter.Load();
            var component = new PlainComponent();
            presenter.Content = component;
            var root = new Border();
            presenter.LoadDecoratorRoot(root);
            var visual = ElementCompositionPreview.GetElementVisual(root);
            Check(visual.Opacity == 0 && !presenter.IsHitTestVisible, "The template was exposed before Loaded.");
            component.Load();
            var fade = Compositor.ActiveKeyFrameAnimations.Single(entry => entry.Target == visual);
            Check(fade.HasExplicitStartKeyFrame && fade.PropertyName == nameof(Visual.Opacity)
                && presenter.IsHitTestVisible && presenter.Opacity == 0.4, "The entrance changed the presenter.");
            component.Unload();
            component.Load();
            Check(Compositor.ActiveKeyFrameAnimations.Count(entry => entry.Target == visual) == 1,
                "Reattaching the decorator replayed the entrance.");

            var delayed = new DelayedComponent();
            presenter.Content = delayed;
            delayed.Load();
            Check(visual.Opacity == 0 && fade.Stopped, "The previous animation was not cleared.");
            presenter.Content = new PlainComponent();
            delayed.Ready.SetResult(true);
            presenter.Dispatcher.Drain();
            Check(visual.Opacity == 0 && !presenter.IsHitTestVisible, "A stale load revealed the replacement.");
            presenter.IsEditing = true;
            Check(visual.Opacity == 1 && presenter.IsHitTestVisible, "Entering edit mode left pending content hidden.");
            presenter.Unload();
        });

        run("WebView2 settings round-trip and passive content disables the whole presenter", () =>
        {
            var services = new ServiceCollection();
            services.AddComponent<WebView2Component, WebView2SettingsControl>();
            using var provider = services.BuildServiceProvider();
            var info = provider.GetRequiredService<ComponentRegistryService>().Find(WebView2Component.Id)!;
            var model = info.CreateSettings();
            var settings = model.GetSettings<WebView2ComponentSettings>();
            var legacySettings = JsonSerializer.Deserialize<WebView2ComponentSettings>("""{"Uri":"https://example.test"}""")!;
            Check(!settings.AllowInteraction && !legacySettings.AllowInteraction, "New and existing webpage settings must default to passive.");
            settings.AllowInteraction = true;
            settings.Uri = " https://example.test/status#today ";
            Check(WebView2ComponentSettings.ParseAddress(settings.Uri)?.Fragment == "#today"
                && WebView2ComponentSettings.ParseAddress("http://example.test") != null
                && WebView2ComponentSettings.ParseAddress("example.test") == null
                && WebView2ComponentSettings.ParseAddress("file:///page.html") == null
                && WebView2ComponentSettings.ParseAddress("   ") == null,
                "The URI parser did not enforce absolute HTTP(S) addresses.");
            var layout = model.Features.Single().GetSettings<LayoutFeatureSettings>();
            Check(layout is { Width: 640, Height: 360, IsAutoWidth: false, IsAutoHeight: false },
                "A new webpage component did not receive fixed viewport dimensions.");

            AutoJsonPolymorphicRegistrationHelper.DiscoverAndRegisterForAssembly(typeof(WebView2ComponentSettings).Assembly);
            var scene = new SceneSettings { Layers = [new LayerSettings { Children = [model] }] };
            var path = Path.Combine(ApplicationData.Current.LocalFolder.Path, "webview2-scene.json");
            ConfigureFileHelper.SaveConfig(path, scene);
            var restored = ConfigureFileHelper.LoadConfigUnWrapped<SceneSettings>(path);
            var copy = ConfigureFileHelper.CopyObject(restored).Layers.Single().Children.Single();
            var copySettings = copy.GetSettings<WebView2ComponentSettings>();
            Check(copy.Id == WebView2Component.Id && copySettings.Uri == settings.Uri && copySettings.AllowInteraction
                && !ReferenceEquals(copy.Settings, restored.Layers.Single().Children.Single().Settings),
                "Saving, reloading and copying the scene lost the address or interaction setting, or shared component settings.");

            var component = new WebView2Component();
            var target = new ComponentPresenter { Content = component };
            Check(!target.IsHitTestVisible && !target.IsContentHitTestVisible,
                "The presenter intercepted input above passive content.");
            component.IsHitTestVisible = true;
            Check(target.IsHitTestVisible && target.IsContentHitTestVisible, "The presenter blocked interactive content.");
            component.IsHitTestVisible = false;
            target.Content = new TextComponent();
            component.IsHitTestVisible = true;
            component.IsHitTestVisible = false;
            Check(target.IsHitTestVisible && target.IsContentHitTestVisible,
                "Replacing passive content did not restore hit testing.");
        });
        run("Component registration validates metadata and container contracts without partial registration", () =>
        {
            var services = new ServiceCollection();
            services.AddComponent<TextComponent>();
            var count = services.Count;
            Throws<ArgumentException>(() => services.AddComponent<TextComponent>());
            Throws<ArgumentException>(() => services.AddComponent<DuplicateComponent>());
            Throws<ArgumentException>(() => services.AddComponent<MissingInfoComponent>());
            Throws<ArgumentException>(() => services.AddComponent<AbstractComponent>());
            Throws<ArgumentException>(() => services.AddComponent<EmptyIdComponent>());
            Throws<ArgumentException>(() => services.AddComponent<MissingContainerSettingsComponent>());
            Throws<ArgumentException>(() => services.AddComponent<MissingContainerMarkerComponent>());
            Check(services.Count == count, "Failed registration modified the service collection.");
            services.AddComponent<TestContainerComponent>();
            using var provider = services.BuildServiceProvider();
            var registry = provider.GetRequiredService<ComponentRegistryService>();
            Check(registry.Registered.Count == 2, "Unexpected registered components.");
            var text = registry.Find(TextComponent.Id)!;
            Check(text.ComponentType == typeof(TextComponent) && text.ClientSettingsType == typeof(TextComponentSettings) && text.SettingsType == null && text.Name == "文本" && !text.IsComponentContainer, "Text metadata was lost.");
            Check(registry.Find("test.container")!.IsComponentContainer, "Container was not marked.");
        });
        run("Component font icons preserve glyphs and use independent FluentIcons sources", () =>
        {
            var noIcon = new ComponentInfoAttribute("test.no-icon", "No icon");
            var descriptionOnly = new ComponentInfoAttribute("test.description", "Description", "Description only");
            Check(noIcon.IconSource == null && descriptionOnly.IconSource == null && descriptionOnly.Description == "Description only", "Icon support broke metadata without icons.");
            var emptyIcon = new ComponentInfoAttribute("test.empty-icon", "Empty icon", "", "Description");
            Check(emptyIcon.IconSource == null && emptyIcon.Description == "Description", "Empty glyph created an icon.");
            const string glyph = "\U000F07F0";
            var info = new ComponentInfoAttribute("test.icon", "Icon", glyph, "Icon description");
            var first = info.IconSource!;
            var second = info.IconSource!;
            Check(info.IconGlyph == glyph && first.Glyph == glyph && second.Glyph == glyph && !ReferenceEquals(first, second), "Supplementary glyphs were changed or icon sources were shared.");
            Check(first.FontFamily!.Source == new FluentIcons.Uwp.FluentIconSource().FontFamily!.Source, "Icon did not use the default FluentIcons font.");
            first.Glyph = "changed";
            Check(info.IconSource!.Glyph == glyph, "Changing one icon source changed stored metadata.");
            var services = new ServiceCollection();
            services.AddComponent<TextComponent>();
            services.AddComponent<PlainComponent>();
            using var provider = services.BuildServiceProvider();
            var registry = provider.GetRequiredService<ComponentRegistryService>();
            var text = registry.Find(TextComponent.Id)!;
            Check(text.Icon == FluentIcons.Common.Icon.Text && text.Description == "显示自定义文本。" && text.IconSource is FluentIcons.Uwp.FluentIconSource { Icon: FluentIcons.Common.Icon.Text } && !ReferenceEquals(text.IconSource, text.IconSource), "Registration lost or cached the icon.");
            Check(registry.Find("test.plain")!.IconSource == null, "Registration added an icon to an iconless component.");
        });
        run("Settings control registration stays separate from the component settings model", () =>
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<ProbeDependency>();
            services.AddSingleton<IComponentsService, ComponentsService>();
            var count = services.Count;
            Throws<ArgumentException>(() => services.AddComponent<TextComponent, AbstractSettingsControl>());
            Check(services.Count == count, "Invalid settings control partially registered the component.");
            services.AddComponent<TextComponent, TestSettingsControl>();
            using var provider = services.BuildServiceProvider();
            var info = provider.GetRequiredService<ComponentRegistryService>().Find(TextComponent.Id)!;
            Check(info.SettingsType == typeof(TestSettingsControl) && info.ClientSettingsType == typeof(TextComponentSettings), "Settings control and model types were confused.");
            var settings = new ComponentSettings
            {
                Id = TextComponent.Id
            };
            var component = (TextComponent)provider.GetRequiredService<IComponentsService>().CreateComponent(settings)!;
            var dependency = provider.GetRequiredService<ProbeDependency>();
            Check(settings.Settings is TextComponentSettings && ReferenceEquals(settings.Settings, component.Settings) && dependency.SettingsControlsCreated == 0, "Component creation instantiated the settings control as a model.");
            var first = provider.GetRequiredService<TestSettingsControl>();
            var second = provider.GetRequiredService<TestSettingsControl>();
            Check(!ReferenceEquals(first, second) && ReferenceEquals(first.Dependency, dependency) && dependency.SettingsControlsCreated == 2, "Settings controls did not use transient constructor injection.");
        });
        run("Component registries belong to individual service providers", () =>
        {
            var first = new ServiceCollection();
            first.AddComponent<TextComponent>();
            var second = new ServiceCollection();
            second.AddComponent<PlainComponent>();
            using var firstProvider = first.BuildServiceProvider();
            using var secondProvider = second.BuildServiceProvider();
            var firstRegistry = firstProvider.GetRequiredService<ComponentRegistryService>();
            var secondRegistry = secondProvider.GetRequiredService<ComponentRegistryService>();
            Check(ReferenceEquals(firstRegistry, firstProvider.GetRequiredService<ComponentRegistryService>()), "Registry was not a singleton.");
            Check(firstRegistry.Find("test.plain") == null && secondRegistry.Find(TextComponent.Id) == null, "Independent hosts shared registration state.");
        });
        run("Component creation injects dependencies and initializes typed settings once", () =>
        {
            var host = CreateHost();
            var factory = host.Services.GetRequiredService<IComponentsService>();
            var settings = new ComponentSettings
            {
                Id = "test.probe"
            };
            var first = (ProbeComponent)factory.CreateComponent(settings)!;
            var second = (ProbeComponent)factory.CreateComponent(settings)!;
            var dependency = host.Services.GetRequiredService<ProbeDependency>();
            Check(!ReferenceEquals(first, second) && dependency.Created == 2, "Component views were shared.");
            Check(ReferenceEquals(first.Dependency, dependency), "Constructor dependency was not injected.");
            Check(settings.Settings is TextComponentSettings && ReferenceEquals(first.Settings, settings.Settings) && ReferenceEquals(first.Settings, second.Settings), "Settings were not initialized or reused.");
            Check(first.SettingsNotifications == 1 && second.SettingsNotifications == 1, "Settings initialization did not notify bindings exactly once.");
            Check(factory.CreateComponent(new ComponentSettings { Id = "test.plain" }) is PlainComponent, "A component without custom settings could not be created.");
        });
        run("Component creation follows shared settings initialization and unknown IDs return empty", () =>
        {
            var factory = CreateHost().Services.GetRequiredService<IComponentsService>();
            var original = new TestContainerSettings();
            var settings = new ComponentSettings
            {
                Id = TextComponent.Id,
                Settings = original
            };
            Check(factory.CreateComponent(settings) is TextComponent && settings.Settings is TextComponentSettings, "Mismatched settings did not follow the shared initialization helper.");
            var failed = new ComponentSettings
            {
                Id = "test.failing"
            };
            Throws<InvalidOperationException>(() => factory.CreateComponent(failed));
            Check(failed.Settings is TextComponentSettings, "Constructor failure discarded the settings initialized by the shared helper.");
            var failedInitialization = new ComponentSettings
            {
                Id = "test.failing-initialization"
            };
            Throws<InvalidOperationException>(() => factory.CreateComponent(failedInitialization));
            Check(failedInitialization.Settings is TextComponentSettings, "Initialization failure discarded the settings initialized by the shared helper.");
            Check(factory.CreateComponent(new ComponentSettings { Id = "unknown", Settings = original }) == null, "An unknown ID did not return empty.");
        });
        run("Layout containers own separate component content across preparation and panel changes", () =>
        {
            var host = CreateHost();
            var dependency = host.Services.GetRequiredService<ProbeDependency>();
            var settings = new ComponentSettings
            {
                Id = "test.probe"
            };
            var layoutSettings = new LayerSettings();
            var layout = new LayoutControl
            {
                Settings = layoutSettings
            };
            layout.Load();
            var first = (ComponentPresenter)layout.CreateItemContainer(settings);
            var second = (ComponentPresenter)layout.CreateItemContainer(settings);
            layout.PrepareItemContainer(first, settings);
            layout.PrepareItemContainer(second, settings);
            Check(!ReferenceEquals(first, second) && first.Content == null && second.Content == null, "Container creation shared presenters or created content before loading.");
            Check(ReferenceEquals(first.DataContext, settings) && ReferenceEquals(first.Settings, settings), "Container preparation did not assign the item context and settings.");
            first.Load();
            second.Load();
            var firstContent = first.Content;
            var secondContent = second.Content;
            Check(firstContent is ProbeComponent && secondContent is ProbeComponent && !ReferenceEquals(firstContent, secondContent) && dependency.Created == 2, "Containers did not own independent component controls.");
            foreach (var kind in new[]
            {
                LayoutKind.Canvas,
                LayoutKind.StackPanel,
                LayoutKind.WrapPanel,
                LayoutKind.Grid
            }

            )
            {
                layoutSettings.Kind = kind;
                layout.PrepareItemContainer(first, settings);
                layout.PrepareItemContainer(second, settings);
                Check(ReferenceEquals(first.Content, firstContent) && ReferenceEquals(second.Content, secondContent), "Repeated preparation overwrote component content with the item.");
            }

            layout.SimulateStaleItemContainerClear(first, settings);
            layout.Dispatcher.Drain();
            Check(ReferenceEquals(first.Settings, settings) && ReferenceEquals(first.Content, firstContent),
                "A stale clear from the previous panel removed an active component container.");
            layout.ClearItemContainer(first, settings);
            first.Unload();
            Check(ReferenceEquals(first.Settings, settings) && first.Content == null, "Clearing and unloading a container retained component content.");
            settings.Settings = new TextComponentSettings();
            Check(dependency.Created == 3 && first.Content == null && second.Content is ProbeComponent, "Clearing one container left it subscribed or detached another container.");
            layout.ClearItemContainer(second, settings);
            second.Unload();
            layout.Unload();
        });
        run("Items panel changes preserve content and recover when Loaded is missing", () =>
        {
            var host = CreateHost();
            var dependency = host.Services.GetRequiredService<ProbeDependency>();
            var presenter = new ComponentPresenter
            {
                Settings = new ComponentSettings
                {
                    Id = "test.probe"
                }
            };
            presenter.Load();
            var firstContent = presenter.Content;
            presenter.PreserveContentForItemsPanelChange();
            presenter.Unload();
            Check(ReferenceEquals(presenter.Content, firstContent), "A transient panel unload discarded component content.");
            presenter.ActivateFromLayout();
            Check(presenter.Content is ProbeComponent && !ReferenceEquals(presenter.Content, firstContent) && dependency.Created == 2,
                "The layout recovered an unloaded presenter without creating its component content.");
            presenter.Unload();
            Check(presenter.Content == null, "A real unload retained component content.");
        });
        run("Reassigned and cleared layout containers ignore detached models and queued changes", () =>
        {
            var host = CreateHost();
            var dependency = host.Services.GetRequiredService<ProbeDependency>();
            var layout = new LayoutControl();
            var oldSettings = new ComponentSettings
            {
                Id = "test.probe"
            };
            var settings = new ComponentSettings
            {
                Id = "test.probe"
            };
            var presenter = (ComponentPresenter)layout.CreateItemContainer(oldSettings);
            layout.PrepareItemContainer(presenter, oldSettings);
            presenter.Load();
            var owner = Window.Current;
            Window.Current = new Window();
            oldSettings.Settings = new TextComponentSettings();
            Window.Current = owner;
            layout.PrepareItemContainer(presenter, settings);
            var content = presenter.Content;
            presenter.Dispatcher.Drain();
            oldSettings.Settings = new TextComponentSettings();
            Check(dependency.Created == 2 && ReferenceEquals(presenter.Content, content) && ReferenceEquals(presenter.DataContext, settings) && ReferenceEquals(presenter.Settings, settings), "Reassignment retained an old subscription or applied an old queued update.");
            Window.Current = new Window();
            settings.Settings = new TextComponentSettings();
            Window.Current = owner;
            layout.ClearItemContainer(presenter, settings);
            presenter.Unload();
            presenter.Dispatcher.Drain();
            settings.Settings = new TextComponentSettings();
            Check(dependency.Created == 2 && presenter.Content == null && ReferenceEquals(presenter.Settings, settings), "Cleared container recreated detached content.");
            layout.PrepareItemContainer(presenter, settings);
            Check(presenter.Content == null, "Reusing an unloaded container created content prematurely.");
            presenter.Load();
            Check(dependency.Created == 3 && presenter.Content is ProbeComponent, "A reused container did not create content on reload.");
            presenter.Unload();
            layout.ClearItemContainer(presenter, settings);
        });
        run("Existing component presenters are used directly and retain their own configuration", () =>
        {
            var host = CreateHost();
            var dependency = host.Services.GetRequiredService<ProbeDependency>();
            var layout = new LayoutControl();
            var settings = new ComponentSettings
            {
                Id = "test.probe"
            };
            var context = new object();
            var presenter = new ComponentPresenter
            {
                Settings = settings,
                DataContext = context
            };
            var container = layout.CreateItemContainer(presenter);
            Check(ReferenceEquals(container, presenter), "Existing presenter received an extra container.");
            layout.PrepareItemContainer(container, presenter);
            presenter.Load();
            var content = presenter.Content;
            layout.ClearItemContainer(container, presenter);
            Check(ReferenceEquals(presenter.Settings, settings) && ReferenceEquals(presenter.DataContext, context) && ReferenceEquals(presenter.Content, content) && content is ProbeComponent, "Container preparation or clearing overwrote an existing presenter's configuration.");
            presenter.Unload();
            settings.Settings = new TextComponentSettings();
            Check(dependency.Created == 1 && presenter.Content == null, "Existing presenter did not detach on unload.");
        });
        run("Presenters create separate controls and default-settings writeback does not recurse", () =>
        {
            var host = CreateHost();
            var dependency = host.Services.GetRequiredService<ProbeDependency>();
            var settings = new ComponentSettings
            {
                Id = "test.probe"
            };
            var first = new ComponentPresenter
            {
                Settings = settings
            };
            var second = new ComponentPresenter
            {
                Settings = settings
            };
            Check(first.Content == null && dependency.Created == 0, "Presenter created before loading.");
            first.Load();
            first.Load();
            second.Load();
            Check(first.Content is ProbeComponent && second.Content is ProbeComponent && !ReferenceEquals(first.Content, second.Content) && dependency.Created == 2, "Loading or default writeback duplicated or shared controls.");
            var replacement = new TextComponentSettings
            {
                Text = "replacement"
            };
            settings.Settings = replacement;
            Check(dependency.Created == 4 && ReferenceEquals(((ProbeComponent)first.Content!).Settings, replacement), "Replacing custom settings did not update both presenters exactly once.");
            first.Unload();
            second.Unload();
            settings.Settings = new TextComponentSettings();
            Check(dependency.Created == 4 && first.Content == null && second.Content == null, "Unloaded presenters retained their subscriptions or content.");
            first.Load();
            Check(dependency.Created == 5, "Reload did not create a fresh control.");
            first.Unload();
        });
        run("Presenters switch settings, detach old models, clear failures and recover", () =>
        {
            var host = CreateHost();
            var dependency = host.Services.GetRequiredService<ProbeDependency>();
            var oldSettings = new ComponentSettings
            {
                Id = "test.probe"
            };
            var presenter = new ComponentPresenter
            {
                Settings = oldSettings
            };
            presenter.Load();
            var settings = new ComponentSettings
            {
                Id = "test.probe"
            };
            presenter.Settings = settings;
            var content = presenter.Content;
            oldSettings.Settings = new TextComponentSettings();
            Check(ReferenceEquals(content, presenter.Content) && dependency.Created == 2, "Replaced settings remained subscribed.");
            settings.Id = "unknown";
            Check(presenter.Content == null, "Unknown ID left stale content.");
            settings.Id = "test.failing";
            Check(presenter.Content == null, "Failed constructor escaped or left stale content.");
            settings.Id = "test.probe";
            Check(presenter.Content is ProbeComponent, "Presenter did not recover.");
            settings.Settings = new TestContainerSettings();
            Check(presenter.Content is ProbeComponent && settings.Settings is TextComponentSettings, "The presenter did not recover through the shared settings initialization helper.");
            settings.Settings = new TextComponentSettings();
            Check(presenter.Content is ProbeComponent, "Valid settings did not restore the component.");
            presenter.Settings = null;
            Check(presenter.Content == null, "Null settings did not clear the content.");
            presenter.Unload();
            presenter.Settings = new ComponentSettings
            {
                Id = TextComponent.Id
            };
            Check(presenter.Content == null, "Unloaded presenter created content.");
            presenter.Load();
            Check(presenter.Content is TextComponent, "Reload ignored the latest settings.");
            presenter.Unload();
        });
        run("Text component binds content and exposes a text target without local typography", () =>
        {
            var factory = CreateHost().Services.GetRequiredService<IComponentsService>();
            var settings = new TextComponentSettings
            {
                Text = "sample"
            };
            var component = (TextComponent)factory.CreateComponent(new ComponentSettings { Id = TextComponent.Id, Settings = settings })!;
            var text = (TextBlock)component.Content!;
            var textBinding = text.Bindings[TextBlock.TextProperty];
            Check(ReferenceEquals(textBinding.Source, settings) && textBinding.Path!.Path == nameof(settings.Text) && textBinding.Mode == BindingMode.OneWay, "Text binding does not target component settings.");
            Check(ReferenceEquals(component.TextElement, text)
                && ReferenceEquals(text.ReadLocalValue(TextBlock.FontSizeProperty), DependencyProperty.UnsetValue)
                && !text.Bindings.ContainsKey(TextBlock.FontSizeProperty),
                "The component retained a local font size or did not expose its text target.");
            var notifications = new List<string?>();
            settings.PropertyChanged += (_, args) => notifications.Add(args.PropertyName);
            settings.Text = "changed";
            Check(notifications.SequenceEqual([nameof(settings.Text)]), "Text settings changes did not notify bindings.");
        });
        run("Clock settings and local time update across midnight and release their timer on unload", () =>
        {
            var timeProvider = new ManualDateTimeProvider
            {
                UtcNow = new DateTimeOffset(2026, 10, 22, 15, 59, 59, TimeSpan.Zero)
            };
            var factory = CreateTimeHost(timeProvider).Services.GetRequiredService<IComponentsService>();
            var settings = new ClockComponentSettings();
            var component = (ClockComponent)factory.CreateComponent(new ComponentSettings
            {
                Id = ClockComponent.Id,
                Settings = settings
            })!;
            component.Load();
            var timer = DispatcherTimer.LastCreated!;
            Check(component.DisplayText == "23:59" && component.HoursText == "23" && component.MinutesText == "59" &&
                component.SecondsText == "" && component.SecondsVisibility == Visibility.Collapsed &&
                component.SeparatorOpacity == 1 && timer.IsEnabled &&
                timer.Interval == TimeSpan.FromMilliseconds(500) && timer.TickSubscribers == 1,
                "The clock did not initialize its local time or timer.");
            settings.ShowSeconds = true;
            Check(component.DisplayText == "23:59:59" && component.SecondsText == "59" &&
                component.SecondsVisibility == Visibility.Visible,
                "Clock settings did not refresh the displayed time.");
            timeProvider.UtcNow = timeProvider.UtcNow.AddSeconds(1);
            timer.Advance();
            Check(component.DisplayText == "00:00:00" && component.HoursText == "00" && component.MinutesText == "00" && component.SecondsText == "00",
                "The clock did not update across midnight.");
            settings.FlashSeparator = true;
            timeProvider.UtcNow = timeProvider.UtcNow.AddMilliseconds(500);
            timer.Advance();
            Check(component.DisplayText == "00:00:00" && component.SeparatorOpacity == 0,
                "The clock separator did not flash transparently while preserving the colon glyph.");
            settings.FlashSeparator = false;
            Check(component.SeparatorOpacity == 1,
                "Disabling separator flash did not restore separator opacity.");
            settings.FlashSeparator = true;
            Check(component.SeparatorOpacity == 0,
                "Re-enabling separator flash during the second half-second did not hide the separator.");
            component.Unload();
            settings.ShowSeconds = false;
            timeProvider.UtcNow = timeProvider.UtcNow.AddMinutes(1);
            timer.Advance();
            Check(!timer.IsEnabled && component.DisplayText == "00:00:00" && component.SeparatorOpacity == 0,
                "An unloaded clock still observed settings or timer ticks.");
            component.Load();
            Check(component.DisplayText == "00:01" && component.SecondsText == "" && component.SecondsVisibility == Visibility.Collapsed &&
                component.SeparatorOpacity == 0 && timer.IsEnabled && timer.TickSubscribers == 1,
                "Reloading the clock did not refresh its time or duplicated its timer.");
            component.Unload();
        });
        run("Clock custom time zone defaults to off and switches between system and selected time zones", () =>
        {
            var timeProvider = new ManualDateTimeProvider
            {
                UtcNow = new DateTimeOffset(2026, 10, 22, 15, 59, 59, TimeSpan.Zero)
            };
            var factory = CreateTimeHost(timeProvider).Services.GetRequiredService<IComponentsService>();
            var settings = new ClockComponentSettings();
            Check(!settings.UseCustomTimeZone && settings.TimeZoneId == "",
                "Clock custom time zone should be disabled with an empty TimeZoneId by default.");

            var component = (ClockComponent)factory.CreateComponent(new ComponentSettings
            {
                Id = ClockComponent.Id,
                Settings = settings
            })!;
            component.Load();
            Check(component.DisplayText == "23:59",
                "Clock did not follow system local time zone when custom time zone is disabled.");

            settings.TimeZoneId = "Tokyo Standard Time";
            Check(component.DisplayText == "23:59",
                "Changing TimeZoneId while UseCustomTimeZone is false should not override system time.");

            settings.UseCustomTimeZone = true;
            Check(component.DisplayText == "00:59",
                "Enabling custom time zone did not display Tokyo time (UTC+9).");

            settings.TimeZoneId = "UTC";
            Check(component.DisplayText == "15:59",
                "Switching custom time zone to UTC did not update the displayed time.");

            settings.TimeZoneId = "America/New_York";
            Check(component.DisplayText == "11:59",
                "Switching custom time zone to an IANA time zone (America/New_York, EDT UTC-4) did not update the displayed time.");

            settings.TimeZoneId = "Invalid/NonExistent_Zone";
            Check(component.DisplayText == "23:59",
                "Invalid time zone ID should safely fall back to system local time.");

            settings.TimeZoneId = "";
            Check(component.DisplayText == "23:59",
                "Empty time zone ID should safely fall back to system local time.");

            settings.TimeZoneId = "Tokyo Standard Time";
            Check(component.DisplayText == "00:59",
                "Restoring a valid custom time zone ID did not update the displayed time.");

            settings.UseCustomTimeZone = false;
            Check(component.DisplayText == "23:59",
                "Disabling custom time zone did not return to system local time.");

            component.Unload();
        });
        run("Date example displays and refreshes the local date independently of the clock", () =>
        {
            var timeProvider = new ManualDateTimeProvider();
            var factory = CreateTimeHost(timeProvider).Services.GetRequiredService<IComponentsService>();
            var component = (DateComponent)factory.CreateComponent(new ComponentSettings { Id = DateComponent.Id })!;
            component.Load();
            var text = (TextBlock)component.Content!;
            var binding = text.Bindings[TextBlock.TextProperty];
            Check(component.DisplayText == "2026年10月23日 星期五" && ReferenceEquals(binding.Source, component) && binding.Path!.Path == nameof(component.DisplayText), "Date component did not initialize with the local date or expose its text binding.");
            var timer = DispatcherTimer.LastCreated!;
            Check(timer.Interval == TimeSpan.FromMinutes(1) && timer.IsEnabled, "Date component did not schedule its daily refresh.");
            timeProvider.UtcNow = timeProvider.UtcNow.AddDays(1);
            timer.Advance();
            Check(component.DisplayText == "2026年10月24日 星期六", "Date component did not refresh after midnight.");
            component.Unload();
            Check(!timer.IsEnabled, "Unloaded date component kept its timer running.");
        });
        run("Date custom time zone defaults to off and switches dates across time zone boundaries", () =>
        {
            var timeProvider = new ManualDateTimeProvider
            {
                UtcNow = new DateTimeOffset(2026, 10, 22, 15, 59, 59, TimeSpan.Zero)
            };
            var factory = CreateTimeHost(timeProvider).Services.GetRequiredService<IComponentsService>();
            var settings = new DateComponentSettings();
            Check(!settings.UseCustomTimeZone && settings.TimeZoneId == "",
                "Date custom time zone should be disabled with an empty TimeZoneId by default.");

            var component = (DateComponent)factory.CreateComponent(new ComponentSettings
            {
                Id = DateComponent.Id,
                Settings = settings
            })!;
            component.Load();
            Check(component.DisplayText == "2026年10月22日 星期四",
                "Date did not follow system local time zone when custom time zone is disabled.");

            settings.TimeZoneId = "Tokyo Standard Time";
            Check(component.DisplayText == "2026年10月22日 星期四",
                "Changing TimeZoneId while UseCustomTimeZone is false should not override system date.");

            settings.UseCustomTimeZone = true;
            Check(component.DisplayText == "2026年10月23日 星期五",
                "Enabling custom time zone did not display Tokyo date (UTC+9, next day).");

            timeProvider.UtcNow = new DateTimeOffset(2026, 10, 23, 2, 30, 0, TimeSpan.Zero);
            settings.TimeZoneId = "America/New_York";
            Check(component.DisplayText == "2026年10月22日 星期四",
                "Switching custom time zone to America/New_York (EDT UTC-4) did not display previous day.");

            settings.TimeZoneId = "Invalid/NonExistent_Zone";
            Check(component.DisplayText == "2026年10月23日 星期五",
                "Invalid time zone ID should safely fall back to system local date.");

            settings.TimeZoneId = "America/New_York";
            Check(component.DisplayText == "2026年10月22日 星期四",
                "Restoring valid custom time zone did not refresh date.");

            component.Unload();
            settings.UseCustomTimeZone = false;
            Check(component.DisplayText == "2026年10月22日 星期四",
                "Unloaded date component still observed settings changes.");

            component.Load();
            Check(component.DisplayText == "2026年10月23日 星期五",
                "Reloading date component did not refresh back to system local date.");
            component.Unload();
        });
        run("Date custom format string updates display text and safely falls back when empty or invalid", () =>
        {
            var timeProvider = new ManualDateTimeProvider
            {
                UtcNow = new DateTimeOffset(2026, 10, 22, 15, 59, 59, TimeSpan.Zero)
            };
            var factory = CreateTimeHost(timeProvider).Services.GetRequiredService<IComponentsService>();
            var settings = new DateComponentSettings();
            Check(settings.Format == DateComponentSettings.DefaultFormat && DateComponentSettings.IsValidFormat(settings.Format),
                "Date format should default to the standard Chinese date format.");

            var legacySettings = JsonSerializer.Deserialize<DateComponentSettings>("{}")!;
            Check(legacySettings.Format == DateComponentSettings.DefaultFormat,
                "Legacy date settings without Format must fall back to the default format.");

            var component = (DateComponent)factory.CreateComponent(new ComponentSettings
            {
                Id = DateComponent.Id,
                Settings = settings
            })!;
            component.Load();
            Check(component.DisplayText == "2026年10月22日 星期四",
                "Date component did not render with the default format.");

            settings.Format = "yyyy/MM/dd ddd";
            Check(DateComponentSettings.IsValidFormat(settings.Format) && component.DisplayText == "2026/10/22 周四",
                "Custom date format did not refresh the displayed text.");

            settings.Format = "M月d日";
            Check(component.DisplayText == "10月22日",
                "Short custom date format did not update the displayed text.");

            settings.Format = "D";
            var expectedLongDate = timeProvider.GetLocalNow().ToString("D", System.Globalization.CultureInfo.GetCultureInfo("zh-CN"));
            Check(DateComponentSettings.IsValidFormat(settings.Format) && component.DisplayText == expectedLongDate,
                "Standard .NET date format specifier did not work.");

            settings.UseCustomTimeZone = true;
            settings.TimeZoneId = "Tokyo Standard Time";
            settings.Format = "yyyy-MM-dd";
            Check(component.DisplayText == "2026-10-23",
                "Custom date format did not combine with custom time zone.");

            settings.Format = "";
            Check(DateComponentSettings.IsValidFormat(settings.Format) && component.DisplayText == "2026年10月23日 星期五",
                "Empty date format should fall back to default format without being flagged invalid.");

            settings.Format = "   ";
            Check(DateComponentSettings.IsValidFormat(settings.Format) && component.DisplayText == "2026年10月23日 星期五",
                "Whitespace date format should fall back to default format without being flagged invalid.");

            settings.Format = "%";
            Check(!DateComponentSettings.IsValidFormat(settings.Format) && component.DisplayText == "2026年10月23日 星期五",
                "Invalid single-character date format should be flagged invalid and fall back to default format.");

            settings.Format = "'unclosed";
            Check(!DateComponentSettings.IsValidFormat(settings.Format) && component.DisplayText == "2026年10月23日 星期五",
                "Unclosed literal in date format should be flagged invalid and fall back to default format.");

            settings.Format = "yyyy.MM.dd";
            Check(DateComponentSettings.IsValidFormat(settings.Format) && component.DisplayText == "2026.10.23",
                "Recovering from an invalid date format did not update the displayed text.");

            component.Unload();
        });
        run("Shared settings update each presenter on its owning view and ignore detached queued changes", () =>
        {
            var host = CreateHost();
            var dependency = host.Services.GetRequiredService<ProbeDependency>();
            var settings = new ComponentSettings
            {
                Id = "test.probe"
            };
            var firstWindow = Window.Current;
            var first = new ComponentPresenter
            {
                Settings = settings
            };
            first.Load();
            var secondWindow = new Window();
            Window.Current = secondWindow;
            var second = new ComponentPresenter
            {
                Settings = settings
            };
            second.Load();
            Window.Current = firstWindow;
            settings.Settings = new TextComponentSettings();
            Check(dependency.Created == 3 && ReferenceEquals(((ProbeComponent)first.Content!).Owner, firstWindow), "Settings change created another view's component on the current view.");
            Window.Current = secondWindow;
            second.Dispatcher.Drain();
            Check(dependency.Created == 4 && ReferenceEquals(((ProbeComponent)second.Content!).Owner, secondWindow), "Dispatched update did not run on its owning view.");
            Window.Current = firstWindow;
            settings.Settings = new TextComponentSettings();
            Window.Current = secondWindow;
            second.Unload();
            second.Dispatcher.Drain();
            Check(dependency.Created == 5 && second.Content == null, "Queued change recreated an unloaded view.");
            Window.Current = firstWindow;
            first.Unload();
        });
        run("Container contracts and nested polymorphic settings round trip through configuration helpers", () =>
        {
            var factory = CreateHost().Services.GetRequiredService<IComponentsService>();
            AutoJsonPolymorphicRegistrationHelper.DiscoverAndRegisterForAssembly(typeof(SceneSettings).Assembly);
            AutoJsonPolymorphicRegistrationHelper.DiscoverAndRegisterForAssembly(typeof(ComponentTests).Assembly);
            AutoJsonPolymorphicRegistrationHelper.DiscoverAndRegisterForCurrentAssembly();
            var root = new ComponentSettings
            {
                Id = "test.container"
            };
            var container = (TestContainerComponent)factory.CreateComponent(root)!;
            container.Settings.Children.Add(new ComponentSettings
            {
                Id = "test.container",
                Settings = new TestContainerSettings
                {
                    Children =
                    [
                        new ComponentSettings
                        {
                            Id = TextComponent.Id,
                            Settings = new TextComponentSettings { Text = "nested" }
                        }
                    ]
                }
            });
            var path = Path.Combine(ApplicationData.Current.LocalFolder.Path, "components.json");
            ConfigureFileHelper.SaveConfig(path, root, true);
            var restored = ConfigureFileHelper.LoadConfigUnWrapped<ComponentSettings>(path);
            var outer = restored.GetSettings<TestContainerSettings>();
            var inner = outer.Children[0].GetSettings<TestContainerSettings>();
            var text = inner.Children[0].GetSettings<TextComponentSettings>();
            Check(text.Text == "nested" && File.ReadAllText(path).Contains("\"$type\""), "Nested interface settings did not round trip.");
            Check(!ReferenceEquals(container.Settings, outer), "Round trip shared configuration objects.");
            var restoredContainer = (TestContainerComponent)factory.CreateComponent(restored)!;
            Check(ReferenceEquals(outer, restoredContainer.Settings), "Container creation replaced its children.");
            Check(factory.CreateComponent(inner.Children[0]) is TextComponent, "Restored child could not be created.");
            var resolver = AutoJsonPolymorphicRegistrationHelper.CreateJsonTypeInfoResolver();
            var info = resolver.GetTypeInfo(typeof(IComponentSettings), new JsonSerializerOptions())!;
            Check(info.PolymorphismOptions!.DerivedTypes.All(type => !type.DerivedType.IsAbstract && !type.DerivedType.ContainsGenericParameters), "Discovery registered non-concrete settings.");
        });
        run("Viewbox container validates defaults, base size resolution, hierarchy, persistence, and rendering bindings", () =>
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<IComponentsService, ComponentsService>();
            services.AddComponent<ViewboxComponent, ViewboxSettingsControl>();
            services.AddComponent<TextComponent>();
            using var provider = services.BuildServiceProvider();
            var registry = provider.GetRequiredService<ComponentRegistryService>();
            var factory = provider.GetRequiredService<IComponentsService>();
            var info = registry.Find(ViewboxComponent.Id)!;
            Check(info.IsComponentContainer && info.ClientSettingsType == typeof(ViewboxComponentSettings) && info.SettingsType == typeof(ViewboxSettingsControl),
                "Viewbox component was not registered as a container with its settings control.");

            var model = info.CreateSettings();
            var settings = model.GetSettings<ViewboxComponentSettings>();
            Check(settings.BaseWidth == ViewboxComponentSettings.DefaultBaseWidth
                && settings.BaseHeight == ViewboxComponentSettings.DefaultBaseHeight
                && !settings.IsAutoBaseWidth
                && !settings.IsAutoBaseHeight
                && settings.Stretch == Windows.UI.Xaml.Media.Stretch.Uniform
                && settings.StretchDirection == StretchDirection.Both
                && settings.AlignmentX == Windows.UI.Xaml.Media.AlignmentX.Center
                && settings.AlignmentY == Windows.UI.Xaml.Media.AlignmentY.Center
                && settings.EffectiveHorizontalAlignment == HorizontalAlignment.Center
                && settings.EffectiveVerticalAlignment == VerticalAlignment.Center
                && settings.EffectiveBaseWidth == ViewboxComponentSettings.DefaultBaseWidth
                && settings.EffectiveBaseHeight == ViewboxComponentSettings.DefaultBaseHeight,
                "Viewbox default settings were unexpected.");

            var changed = new List<string>();
            settings.PropertyChanged += (_, args) => changed.Add(args.PropertyName ?? string.Empty);
            settings.IsAutoBaseWidth = true;
            settings.BaseHeight = -10;
            settings.AlignmentX = Windows.UI.Xaml.Media.AlignmentX.Left;
            settings.AlignmentY = Windows.UI.Xaml.Media.AlignmentY.Bottom;
            Check(double.IsNaN(settings.EffectiveBaseWidth) && double.IsNaN(settings.EffectiveBaseHeight)
                && settings.EffectiveHorizontalAlignment == HorizontalAlignment.Left
                && settings.EffectiveVerticalAlignment == VerticalAlignment.Bottom
                && changed.Contains(nameof(ViewboxComponentSettings.EffectiveBaseWidth))
                && changed.Contains(nameof(ViewboxComponentSettings.EffectiveBaseHeight))
                && changed.Contains(nameof(ViewboxComponentSettings.EffectiveHorizontalAlignment))
                && changed.Contains(nameof(ViewboxComponentSettings.EffectiveVerticalAlignment)),
                "Viewbox effective dimensions or alignment did not update as expected.");

            settings.IsAutoBaseWidth = false;
            settings.BaseWidth = 640;
            settings.BaseHeight = 360;
            settings.Stretch = Windows.UI.Xaml.Media.Stretch.UniformToFill;
            settings.StretchDirection = StretchDirection.DownOnly;
            settings.AlignmentX = Windows.UI.Xaml.Media.AlignmentX.Right;
            settings.AlignmentY = Windows.UI.Xaml.Media.AlignmentY.Top;

            var child = registry.Find(TextComponent.Id)!.CreateSettings();
            child.GetSettings<TextComponentSettings>().Text = "scaled";
            Check(SceneHierarchyEditing.CanAccept(model, child) && ReferenceEquals(SceneHierarchyEditing.GetChildren(model), settings.Children),
                "Viewbox container did not integrate with scene hierarchy editing.");
            settings.Children.Add(child);

            var component = (ViewboxComponent)factory.CreateComponent(model)!;
            var root = (Grid)component.Content!;
            var viewbox = (Viewbox)root.Children.Single();
            var layout = (LayoutControl)viewbox.Child!;
            Check(viewbox.Stretch == Windows.UI.Xaml.Media.Stretch.UniformToFill
                && viewbox.StretchDirection == StretchDirection.DownOnly
                && viewbox.HorizontalAlignment == HorizontalAlignment.Right
                && viewbox.VerticalAlignment == VerticalAlignment.Top
                && layout.Width == 640
                && layout.Height == 360
                && layout.Settings?.Kind == LayoutKind.Grid
                && ReferenceEquals(layout.ItemsSource, settings.Children),
                "Viewbox component did not bind stretch parameters, alignment, base size, and fixed grid layout.");

            AutoJsonPolymorphicRegistrationHelper.DiscoverAndRegisterForAssembly(typeof(ViewboxComponentSettings).Assembly);
            var scene = new SceneSettings { Layers = [new LayerSettings { Children = [model] }] };
            var path = Path.Combine(ApplicationData.Current.LocalFolder.Path, "viewbox-scene.json");
            ConfigureFileHelper.SaveConfig(path, scene);
            var restored = ConfigureFileHelper.LoadConfigUnWrapped<SceneSettings>(path);
            var restoredModel = restored.Layers.Single().Children.Single();
            var restoredSettings = restoredModel.GetSettings<ViewboxComponentSettings>();
            var json = File.ReadAllText(path);
            Check(!json.Contains(nameof(ViewboxComponentSettings.EffectiveBaseWidth))
                && !json.Contains(nameof(ViewboxComponentSettings.EffectiveBaseHeight))
                && !json.Contains(nameof(ViewboxComponentSettings.EffectiveHorizontalAlignment))
                && !json.Contains(nameof(ViewboxComponentSettings.EffectiveVerticalAlignment))
                && restoredModel.Id == ViewboxComponent.Id
                && restoredSettings.BaseWidth == 640
                && restoredSettings.BaseHeight == 360
                && !restoredSettings.IsAutoBaseWidth
                && !restoredSettings.IsAutoBaseHeight
                && restoredSettings.Stretch == Windows.UI.Xaml.Media.Stretch.UniformToFill
                && restoredSettings.StretchDirection == StretchDirection.DownOnly
                && restoredSettings.AlignmentX == Windows.UI.Xaml.Media.AlignmentX.Right
                && restoredSettings.AlignmentY == Windows.UI.Xaml.Media.AlignmentY.Top
                && restoredSettings.Children.Single().GetSettings<TextComponentSettings>().Text == "scaled",
                "Viewbox settings and children did not round trip through serialization.");

            var copy = ConfigureFileHelper.CopyObject(restored);
            var copiedModel = copy.Layers.Single().Children.Single();
            var copiedSettings = copiedModel.GetSettings<ViewboxComponentSettings>();
            Check(!ReferenceEquals(copiedSettings, restoredSettings)
                && copiedSettings.Children.Single().GetSettings<TextComponentSettings>().Text == "scaled",
                "Copying a scene containing a Viewbox container shared settings or lost children.");
        });
    }

    private static IHost CreateHost()
    {
        var host = new HostBuilder().ConfigureLogging(logging => logging.AddDebug()).ConfigureServices((_, services) =>
        {
            services.AddSingleton<ProbeDependency>();
            services.AddSingleton<FeatureRegistryService>();
            services.AddSingleton<IFeatureService, FeatureService>();
            services.AddSingleton<IComponentsService, ComponentsService>();
            services.AddComponent<TextComponent>();
            services.AddComponent<ProbeComponent>();
            services.AddComponent<PlainComponent>();
            services.AddComponent<FailingComponent>();
            services.AddComponent<FailingInitializationComponent>();
            services.AddComponent<TestContainerComponent>();
        }).Build();
        IAppHost.Host = host;
        return host;
    }

    private static IHost CreateTimeHost(TimeProvider timeProvider)
    {
        var host = new HostBuilder().ConfigureLogging(logging => logging.AddDebug()).ConfigureServices((_, services) =>
        {
            services.AddSingleton(timeProvider);
            services.AddSingleton<IComponentsService, ComponentsService>();
            services.AddComponent<DateComponent>();
            services.AddComponent<ClockComponent>();
        }).Build();
        IAppHost.Host = host;
        return host;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new Exception(message);
        }
    }

    private static void Throws<T>(Action action)
        where T : Exception
    {
        try
        {
            action();
        }
        catch (T)
        {
            return;
        }

        throw new Exception($"Expected {typeof(T).Name}.");
    }

    public sealed class ProbeDependency
    {
        public int Created
        {
            get; set;
        }
        public int SettingsControlsCreated
        {
            get; set;
        }
    }

    public sealed class TestSettingsControl : UserControl
    {
        public ProbeDependency Dependency
        {
            get;
        }

        public TestSettingsControl(ProbeDependency dependency)
        {
            Dependency = dependency;
            dependency.SettingsControlsCreated++;
        }
    }

    public abstract class AbstractSettingsControl : UserControl;
    public abstract class IntermediateComponent : ComponentBase<TextComponentSettings>;
    [ComponentInfo("test.probe", "Probe")]
    public sealed class ProbeComponent : IntermediateComponent
    {
        public ProbeDependency Dependency
        {
            get;
        }
        public Window Owner { get; } = Window.Current;
        public int SettingsNotifications
        {
            get; private set;
        }

        public ProbeComponent(ProbeDependency dependency)
        {
            Dependency = dependency;
            dependency.Created++;
            PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(Settings))
                {
                    SettingsNotifications++;
                }
            };
        }
    }

    [ComponentInfo("test.plain", "Plain")]
    public sealed class PlainComponent : ComponentBase;
    private sealed class DelayedComponent : ComponentBase, IComponentLoadState
    {
        public TaskCompletionSource<bool> Ready { get; } = new();
        public Task<bool> LoadCompletion => Ready.Task;
    }

    [ComponentInfo(TextComponent.Id, "Duplicate")]
    public sealed class DuplicateComponent : ComponentBase;
    public sealed class MissingInfoComponent : ComponentBase;
    [ComponentInfo("test.abstract", "Abstract")]
    public abstract class AbstractComponent : ComponentBase;
    [ComponentInfo("", "Empty")]
    public sealed class EmptyIdComponent : ComponentBase;
    [ContainerComponent]
    [ComponentInfo("test.invalid-container", "Invalid")]
    public sealed class MissingContainerSettingsComponent : ComponentBase<TextComponentSettings>;
    [ComponentInfo("test.unmarked-container", "Invalid")]
    public sealed class MissingContainerMarkerComponent : ComponentBase<TestContainerSettings>;
    [ComponentInfo("test.failing", "Failing")]
    public sealed class FailingComponent : ComponentBase<TextComponentSettings>
    {
        public FailingComponent() => throw new InvalidOperationException("Simulated component creation failure.");
    }

    [ComponentInfo("test.failing-initialization", "Failing initialization")]
    public sealed class FailingInitializationComponent : ComponentBase<TextComponentSettings>
    {
        protected override void OnSettingsChanged() => throw new InvalidOperationException("Simulated settings initialization failure.");
    }

    [ContainerComponent]
    [ComponentInfo("test.container", "Container")]
    public sealed class TestContainerComponent : ComponentBase<TestContainerSettings>;
    [AutoJsonTypeName("test-container")]
    public sealed class TestContainerSettings : ObservableObject, IComponentContainerSettings
    {
        private ObservableCollection<ComponentSettings> _children = [];
        public ObservableCollection<ComponentSettings> Children
        {
            get => _children; set => SetProperty(ref _children, value);
        }
    }

    public abstract class AbstractSettings : IComponentSettings;
    public class OpenSettings<T> : IComponentSettings;

    private sealed class ManualDateTimeProvider : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = new(2026, 10, 22, 16, 30, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone { get; } = TimeZoneInfo.CreateCustomTimeZone("Test/HongKong", TimeSpan.FromHours(8), "Test Hong Kong", "Test Hong Kong");
        public override DateTimeOffset GetUtcNow() => UtcNow;
    }
}
