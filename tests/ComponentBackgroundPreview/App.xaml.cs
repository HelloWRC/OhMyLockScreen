using OhMyLockScreen.Shared.Controls.Editing;
using System.Net.Http;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OhMyLockScreen.Shared.Helpers.Serialization;
using OhMyLockScreen.Controls.Editor;
using OhMyLockScreen.Controls.Components;
using OhMyLockScreen.Models.Features.Appearance;
using OhMyLockScreen.Services;
using OhMyLockScreen.Services.Media;
using OhMyLockScreen.Services.Scene;
using OhMyLockScreen.Services.SystemStatus;
using OhMyLockScreen.Services.FeatureHost;
using OhMyLockScreen.Services.Features.Appearance;
using OhMyLockScreen.Services.Features.Layout;
using OhMyLockScreen.Core;
using OhMyLockScreen.Shared.Abstractions.Services.FeatureHost;
using OhMyLockScreen.Shared.Abstractions.Services.Media;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using OhMyLockScreen.Shared.Abstractions.Services.SystemStatus;
using OhMyLockScreen.Shared.Abstractions.Services.Weather;
using OhMyLockScreen.Shared.Extensions.Registry;
using OhMyLockScreen.Shared.Extensions.Scene;
using OhMyLockScreen.Shared.Controls.Scene;
using OhMyLockScreen.Shared.Controls.UI;
using OhMyLockScreen.Shared.Extensions.FeatureHost;
using OhMyLockScreen.Shared.Models.FeatureHost;
using OhMyLockScreen.Shared.Models.SystemStatus;
using OhMyLockScreen.Shared.Models.Weather;
using Windows.ApplicationModel.Activation;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Automation;
using Windows.UI.Xaml.Automation.Peers;
using Windows.UI.Xaml.Automation.Provider;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;

namespace ComponentBackgroundPreview;

public sealed partial class App : Application
{
    private readonly TextBlock _status = new() { Text = "正在验证原生组件背景与边框…", Margin = new Thickness(16) };
    private ComponentPresenter _presenter = null!;
    private readonly List<string> _report = [];

    public App()
    {
        UwpConfiguration.Initialize();
        var lightFlag = Path.Combine(ApplicationData.Current.LocalFolder.Path, "force-light-theme.flag");
        if (File.Exists(lightFlag))
        {
            File.Delete(lightFlag);
            RequestedTheme = ApplicationTheme.Light;
        }

        UnhandledException += (_, args) =>
        {
            args.Handled = true;
            File.WriteAllText(Path.Combine(ApplicationData.Current.LocalFolder.Path, "report.txt"), "FAIL: " + args.Exception);
        };
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        if (args.Arguments == "toast")
        {
            LaunchToastPreview();
            return;
        }

        if (args.Arguments == "transform3d")
        {
            LaunchTransformPreview();
            return;
        }

        if (args.Arguments == "countdown")
        {
            LaunchCountdownPreview();
            return;
        }

        if (args.Arguments == "ruleset")
        {
            LaunchRulesetPreview();
            return;
        }

        if (args.Arguments.Contains("parallax", StringComparison.OrdinalIgnoreCase))
        {
            LaunchParallaxPreview();
            return;
        }

        if (args.Arguments.Contains("static-background", StringComparison.OrdinalIgnoreCase))
        {
            LaunchStaticBackgroundPreview();
            return;
        }

        if (args.Arguments.Contains("scene-preview-card", StringComparison.OrdinalIgnoreCase))
        {
            LaunchScenePreviewCardPreview();
            return;
        }

        if (args.Arguments.Contains("scene-list-motion", StringComparison.OrdinalIgnoreCase))
        {
            LaunchSceneListMotionPreview();
            return;
        }

        if (args.Arguments.Contains("opacity", StringComparison.OrdinalIgnoreCase))
        {
            LaunchOpacityPreview();
            return;
        }

        if (args.Arguments.Contains("stroke", StringComparison.OrdinalIgnoreCase))
        {
            LaunchStrokePreview();
            return;
        }

        if (args.Arguments.Contains("shadow", StringComparison.OrdinalIgnoreCase))
        {
            LaunchShadowPreview();
            return;
        }

        if (args.Arguments.Contains("clock-flash", StringComparison.OrdinalIgnoreCase))
        {
            LaunchClockFlashPreview();
            return;
        }

        if (args.Arguments.Contains("acrylic-foreground", StringComparison.OrdinalIgnoreCase))
        {
            LaunchAcrylicForegroundPreview();
            return;
        }

        if (args.Arguments.Contains("webview2", StringComparison.OrdinalIgnoreCase))
        {
            LaunchWebView2Preview(args.Arguments == "webview2-missing-runtime");
            return;
        }

        if (args.Arguments == "auto-preview")
        {
            LaunchSceneBlobPreview(automaticPreview: true);
            return;
        }

        if (args.Arguments.Contains("scene-blobs", StringComparison.OrdinalIgnoreCase))
        {
            LaunchSceneBlobPreview();
            return;
        }

        if (args.Arguments.Contains("spectrum", StringComparison.OrdinalIgnoreCase))
        {
            LaunchSpectrumPreview();
            return;
        }

        if (args.Arguments.Contains("system-status", StringComparison.OrdinalIgnoreCase))
        {
            LaunchSystemStatusPreview();
            return;
        }

        if (args.Arguments.Contains("media", StringComparison.OrdinalIgnoreCase))
        {
            LaunchMediaPreview();
            return;
        }

        // This package has separate app data and no lock-screen extension or settings services.
        var mediaSource = new PreviewMediaSource();
        IAppHost.Host = new HostBuilder().ConfigureServices(services =>
        {
            services.AddLogging();
            services.AddSingleton<IFeatureService, FeatureService>();
            services.AddSingleton<IComponentsService, ComponentsService>();
            services.AddSingleton(TimeProvider.System);
            services.AddSingleton<FontCatalogService>();
            services.AddSingleton<IEditorFontCatalog>(provider => provider.GetRequiredService<FontCatalogService>());
            services.AddPropertyEditorTemplate<PreviewValue>("preview.value", "PreviewValueTemplate");
            services.AddPropertyEditorTemplate<string>("preview.text", "PreviewValueTemplate");
            services.AddPropertyEditorTemplate<string>("preview.lifecycle", "LifecycleEditorTemplate");
            services.AddSingleton(mediaSource);
            services.AddSingleton<IMediaSessionSource>(mediaSource);
            services.AddSingleton<MediaStateService>();
            services.AddSingleton<IMediaStateService>(provider => provider.GetRequiredService<MediaStateService>());
            services.AddSingleton<ISystemStatusSource, PreviewSystemStatusSource>();
            services.AddSingleton<SystemStatusService>();
            services.AddSingleton<ISystemStatusService>(provider => provider.GetRequiredService<SystemStatusService>());
            services.AddSingleton(provider => new SettingsService(
                provider.GetRequiredService<ILogger<SettingsService>>(),
                Path.Combine(ApplicationData.Current.LocalFolder.Path, "theme-preview-settings.json")));
            services.AddSingleton(provider => new WeatherService(
                provider.GetRequiredService<SettingsService>(),
                new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }),
                provider.GetRequiredService<TimeProvider>(),
                provider.GetRequiredService<ILogger<WeatherService>>()));
            services.AddSingleton<IWeatherService>(provider => provider.GetRequiredService<WeatherService>());
            services.AddWeatherIconTemplate(WeatherIconIds.Lucide, "Lucide（默认）", "LucideWeatherIconTemplate");
            services.AddFeature<BackgroundFeature>();
            services.AddFeature<BorderFeature>();
            services.AddFeature<TextFeature>();
            services.AddFeature<FontFeature>();
            services.AddFeature<ForegroundFeature>();
            services.AddFeature<ShadowFeature, ShadowSettingsControl>();
            services.AddFeature<ThemeFeature>();
            services.AddFeature<LayoutFeature>();
            services.AddFeature<GridLayoutFeature>();
            services.AddComponent<TextComponent, GeneratedComponentSettingsControl>();
            services.AddComponent<ClockComponent, ClockSettingsControl>();
            services.AddComponent<DateComponent, DateSettingsControl>();
            services.AddComponent<CountdownComponent, CountdownSettingsControl>();
            services.AddComponent<WeatherComponent, GeneratedComponentSettingsControl>();
            services.AddComponent<SystemStatusComponent, GeneratedComponentSettingsControl>();
            services.AddComponent<AudioSpectrumComponent, GeneratedComponentSettingsControl>();
            services.AddComponent<VideoComponent, VideoSettingsControl>();
            services.AddComponent<WebView2Component, WebView2SettingsControl>();
            services.AddComponent<ContainerComponent, ContainerSettingsControl>();
            services.AddComponent<ViewboxComponent, ViewboxSettingsControl>();
            services.AddComponent<MediaComponent, GeneratedComponentSettingsControl>();
            services.AddComponent<MediaTextComponent, GeneratedComponentSettingsControl>();
            services.AddComponent<MediaControllerComponent, GeneratedComponentSettingsControl>();
            services.AddComponent<MediaCoverComponent, GeneratedComponentSettingsControl>();
            services.AddComponent<MediaProgressComponent, GeneratedComponentSettingsControl>();
            services.AddSingleton(new OhMyLockScreen.Services.WebView.WebPackageCacheService(
                Path.Combine(ApplicationData.Current.TemporaryFolder.Path, "component-preview")));
        }).Build();
        if (args.Arguments == "component-editors")
        {
            LaunchComponentEditors();
            return;
        }
        if (args.Arguments == "property-editor")
        {
            LaunchPropertyPreview();
            return;
        }
        if (args.Arguments == "theme")
        {
            LaunchThemePreview();
            return;
        }
        if (args.Arguments == "theme-light-cold-start")
        {
            LaunchLightColdStartThemePreview();
            return;
        }

        _presenter = new ComponentPresenter { Width = 240, Height = 120 };
        var root = new StackPanel { Background = new SolidColorBrush(Colors.Black), Spacing = 16 };
        root.Children.Add(_status);
        root.Children.Add(_presenter);
        root.Loaded += async (_, _) =>
        {
            await VerifyAsync(root);
            if (args.Arguments == "features") Exit();
        };
        Window.Current.Content = root;
        Window.Current.Activate();
    }

    private async Task VerifyAsync(StackPanel root)
    {
        try
        {
            await Task.Delay(100);
            await VerifyBackgroundEditorAsync(root);
            var content = new UserControl { Content = new TextBlock { Text = "组件内容", Foreground = new SolidColorBrush(Colors.White) } };
            _presenter.Content = content;
            _presenter.UpdateLayout();
            await Task.Delay(100);
            Check(!_presenter.Decorators.TryGetShared<Border>(DecoratorKeys.Border, out _),
                "Presenter exposes no decoration border before any background or border feature is attached");

            var backgroundSettings = new BackgroundFeatureSettings { Background = new SolidColorBrush(Colors.Red) };
            using var backgroundFeature = new BackgroundFeature();
            backgroundFeature.SetSettings(backgroundSettings);
            backgroundFeature.Attach(_presenter);
            _presenter.UpdateLayout();
            await Task.Delay(100);
            Check(_presenter.Decorators.TryGetShared<Border>(DecoratorKeys.Border, out var border),
                "BackgroundFeature acquires a shared decoration border");
            await ExpectPixelAsync(Colors.Red, "Features can paint the shared decoration border dynamically");
            Check(ReferenceEquals(_presenter.Content, content), "The wrapper preserves the original component instance");

            backgroundSettings.Background = new SolidColorBrush(Colors.Blue);
            await ExpectPixelAsync(Colors.Blue, "Replacing the background updates the rendered pixels");

            backgroundSettings.Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0.5),
                EndPoint = new Windows.Foundation.Point(1, 0.5),
                GradientStops =
                {
                    new GradientStop { Color = Colors.Red, Offset = 0 },
                    new GradientStop { Color = Colors.Blue, Offset = 1 }
                }
            };
            var gradient = await RenderAsync();
            var left = Pixel(gradient, 2);
            var right = Pixel(gradient, gradient.Width - 3);
            Check(left.A == 255 && right.A == 255 && left.R > right.R && right.B > left.B,
                "Linear gradients are painted across the wrapper bounds");
            Check(Math.Abs(content.ActualWidth - _presenter.ActualWidth) < 1
                && Math.Abs(content.ActualHeight - _presenter.ActualHeight) < 1,
                "Component and background bounds match for the gradient adorner");

            backgroundSettings.Background = null;
            await ExpectPixelAsync(Colors.Transparent, "Clearing the background clears the rendered pixels");

            backgroundSettings.Background = new SolidColorBrush(Colors.Green);
            var replacement = new UserControl { Content = new TextBlock { Text = "替换的组件" } };
            _presenter.Content = replacement;
            _presenter.UpdateLayout();
            await Task.Delay(100);
            Check(_presenter.Decorators.TryGetShared<Border>(DecoratorKeys.Border, out var retainedBorder)
                && ReferenceEquals(retainedBorder, border),
                "Replacing content retains the active shared decoration border");
            await ExpectPixelAsync(Colors.Green, "Replacing content retains the painted decoration border");
            content.Background = new SolidColorBrush(Colors.Red);
            await ExpectPixelAsync(Colors.Green, "The old component no longer controls the wrapper");

            var otherPresenter = new ComponentPresenter { Width = 160, Height = 80 };
            root.Children.Add(otherPresenter);
            await Task.Delay(100);
            otherPresenter.Content = new UserControl();
            using (var otherBackgroundFeature = new BackgroundFeature())
            {
                otherBackgroundFeature.SetSettings(new BackgroundFeatureSettings { Background = new SolidColorBrush(Colors.Yellow) });
                otherBackgroundFeature.Attach(otherPresenter);
                otherPresenter.UpdateLayout();
                await Task.Delay(100);
                Check(otherPresenter.Decorators.TryGetShared<Border>(DecoratorKeys.Border, out var otherBorder)
                    && !ReferenceEquals(otherBorder, border),
                    "Another presenter creates its own independent shared decoration border");
                var otherImage = await RenderAsync(otherPresenter);
                var otherPixel = Pixel(otherImage, otherImage.Width - 3);
                Check(otherPixel.A == 255 && otherPixel.R == 255 && otherPixel.G == 255 && otherPixel.B == 0,
                    "Another presenter paints its own independent decoration border");
                await ExpectPixelAsync(Colors.Green, "Multiple presenters keep independent background bindings");
            }
            root.Children.Remove(otherPresenter);

            root.Children.Remove(_presenter);
            await Task.Delay(100);
            Check(border!.Child == null, "Unloading the presenter tears down the chained decorator tree");
            root.Children.Add(_presenter);
            // Loaded recreates content as it does in the app; provide a fresh component afterwards.
            await Task.Delay(100);
            _presenter.Content = replacement;
            _presenter.UpdateLayout();
            await Task.Delay(100);
            Check(_presenter.Decorators.TryGetShared<Border>(DecoratorKeys.Border, out var reloadedBorder)
                && ReferenceEquals(reloadedBorder, border)
                && border.Child != null,
                "Reloading the presenter restores the shared decoration border in the visual tree");
            await ExpectPixelAsync(Colors.Green, "The default template still paints after unload and reload");

            backgroundFeature.Detach();
            Check(!_presenter.Decorators.TryGetShared<Border>(DecoratorKeys.Border, out _),
                "Detaching the final background feature removes the shared decoration border");
            await VerifyBorderAsync(root);
            await VerifyTypographyAsync(root);
            await VerifyDropPositionAsync(root);
            await VerifyRealizedGridDropAsync(root);
            await VerifyReorderedForegroundAsync(root);
        }
        catch (Exception exception)
        {
            _report.Add("FAIL: " + exception);
        }

        _status.Text = _report.Any(line => line.StartsWith("FAIL:")) ? "FAIL" : $"PASS: {_report.Count} native rendering checks";
        var reportFile = await ApplicationData.Current.LocalFolder.CreateFileAsync("report.txt", CreationCollisionOption.ReplaceExisting);
        await FileIO.WriteTextAsync(reportFile, string.Join(Environment.NewLine, _report));
    }

    private async Task VerifyBackgroundEditorAsync(StackPanel root)
    {
        var features = IAppHost.GetRequiredService<IFeatureService>();
        var info = new FeatureInfo { Id = "omls.features.appearance.background" };
        using var feature = (BackgroundFeature)features.CreateFeature(info)!;
        var brush = new SolidColorBrush(Colors.Black) { Opacity = 0.25 };
        feature.Settings.Background = brush;

        var generated = features.CreateSettingsControl(info)!;
        root.Children.Add(generated);
        await Task.Delay(150);
        var generatedBrush = FindDropVisual<BrushEditControl>(generated)!;
        Check(ReferenceEquals(generatedBrush.Brush, brush) && !generatedBrush.IsPopupInitialized,
            "Generated background binds its brush without constructing popup content");
        root.Children.Remove(generated);

        var brushEditor = (BrushEditControl)((DataTemplate)Resources["BrushLoadFixture"]).LoadContent();
        brushEditor.DataContext = feature.Settings.BaseValues;
        var editor = brushEditor;
        Check(ReferenceEquals(brushEditor.Brush, brush) && !brushEditor.IsPopupInitialized,
            "The XAML-created background editor binds the brush before initializing its input");

        var replacement = new AcrylicBrush { TintColor = Colors.Red, TintOpacity = 0.1, Opacity = 0.75 };
        brushEditor.Loaded += ReplaceBrushOnFirstLoad;
        root.Children.Add(editor);
        await Task.Delay(100);
        var summary = (TextBlock)brushEditor.FindName("SummaryText");
        Check(!brushEditor.IsPopupInitialized && summary.Text == "亚克力",
            "Brush replacement updates the collapsed trigger without creating the popup");
        var triggerButton = (Button)brushEditor.FindName("TriggerButton");
        ((IInvokeProvider)new ButtonAutomationPeer(triggerButton).GetPattern(PatternInterface.Invoke)).Invoke();
        await Task.Delay(150);
        Check(brushEditor.IsPopupInitialized && brushEditor.IsEditorOpen, "First open realizes the deferred popup");
        var opacity = (Microsoft.UI.Xaml.Controls.NumberBox)brushEditor.FindName("OpacityInput");
        var picker = (Microsoft.UI.Xaml.Controls.ColorPicker)brushEditor.FindName("Picker");
        var selector = (CommunityToolkit.WinUI.Controls.Segmented)brushEditor.FindName("TypeSelector");
        Check(ReferenceEquals(feature.Settings.Background, replacement) && selector.SelectedIndex == 5
            && picker.Visibility == Visibility.Visible && picker.Color == Colors.Red
            && opacity.Value == 0.75,
            $"The inspector displays the latest bound brush after its native controls load (index={selector.SelectedIndex}, color={picker.Color}, opacity={opacity.Value}, text={opacity.Text})");
        Check(FrameworkElementAutomationPeer.CreatePeerForElement(selector) is SelectorAutomationPeer peer
            && peer.GetPattern(PatternInterface.Selection) is ISelectionProvider,
            "The brush type selector exposes a native SelectorAutomationPeer for UI Automation");
        var editorPopup = (Windows.UI.Xaml.Controls.Primitives.Popup)brushEditor.FindName("EditorPopup");
        Check(editorPopup.IsOpen
            && opacity.Text.Contains('%')
            && selector.ItemsPanelRoot is CommunityToolkit.WinUI.Controls.EqualPanel { HorizontalAlignment: HorizontalAlignment.Stretch }
            && selector.ActualWidth >= 300,
            "Opening the brush editor popup preserves stretched EqualPanel layout");
        var closeButton = (Button)brushEditor.FindName("ClosePopupButton");
        ((IInvokeProvider)new ButtonAutomationPeer(closeButton).GetPattern(PatternInterface.Invoke)).Invoke();
        await Task.Delay(100);
        Check(!editorPopup.IsOpen, "The brush editor popup closes via its top-right close button");

        void ReplaceBrushOnFirstLoad(object sender, RoutedEventArgs args)
        {
            brushEditor.Loaded -= ReplaceBrushOnFirstLoad;
            feature.Settings.Background = replacement;
            Check(!brushEditor.IsPopupInitialized, "A binding change during Loaded does not realize the popup");
        }

        root.Children.Remove(editor);
        await Task.Delay(100);
        feature.Settings.Background = new SolidColorBrush(Colors.White) { Opacity = 0.5 };
        root.Children.Add(editor);
        await Task.Delay(100);
        brushEditor.OpenEditor();
        await Task.Delay(100);
        Check(ReferenceEquals(brushEditor.Brush, feature.Settings.Background) && opacity.Value == 0.5 &&
            ReferenceEquals(picker, brushEditor.FindName("Picker")) && picker.Color == Colors.White,
            "Reopening reuses the popup and displays the latest brush after reload");
        brushEditor.CloseEditor();
        root.Children.Remove(editor);
    }

    private async Task VerifyBorderAsync(StackPanel root)
    {
        var service = IAppHost.GetRequiredService<IFeatureService>();
        var info = new FeatureInfo { Id = "omls.features.appearance.border" };
        using var feature = (BorderFeature)service.CreateFeature(info)!;
        var settings = feature.Settings;
        Check(Resources.TryGetValue("SystemControlForegroundBaseHighBrush", out var resource)
            && resource is SolidColorBrush themeBrush && settings.BorderBrush is SolidColorBrush copiedBrush
            && copiedBrush.Color.Equals(themeBrush.Color) && !ReferenceEquals(copiedBrush, themeBrush),
            "The default outline copies the native theme foreground color");
        feature.Attach(_presenter);
        Check(_presenter.Decorators.TryGetShared<Border>(DecoratorKeys.Border, out var border),
            "Attaching BorderFeature acquires the shared decoration border");
        Check(border!.BorderThickness.Equals(new Thickness(1)), "The native default border is one unit thick");

        var editor = service.CreateSettingsControl(info)!;
        editor.Width = 325;
        editor.TargetElement = border;
            var scroll = new ScrollViewer { Content = editor, MaxHeight = 680 };
            root.Children.Add(scroll);
            root.UpdateLayout();
            await Task.Delay(150);

            var inputs = Descendants(editor).OfType<DraggableNumberBox>()
                .Where(input => AutomationProperties.GetName(input) is var name
                    && (name.EndsWith("边框粗细") || name.EndsWith("圆角") || name.EndsWith("内边距")))
                .ToDictionary(AutomationProperties.GetName);
            Check(inputs.Count == 12, "The native editor presents all twelve named geometry inputs");
            string[] names = ["左边框粗细", "上边框粗细", "右边框粗细", "下边框粗细",
                "左上圆角", "右上圆角", "右下圆角", "左下圆角",
                "左内边距", "上内边距", "右内边距", "下内边距"];
            for (var index = 0; index < names.Length; index++)
            {
                inputs[names[index]].Value = index + 2.5;
            }

            Check(border.BorderThickness.Equals(new Thickness(2.5, 3.5, 4.5, 5.5))
                && border.CornerRadius.Equals(new CornerRadius(6.5, 7.5, 8.5, 9.5))
                && border.Padding.Equals(new Thickness(10.5, 11.5, 12.5, 13.5)),
                "All native NumberBox bindings preserve asymmetric border geometry");
            settings.BorderThickness = new Thickness(10, 11, 12, 13);
            Check(inputs["左边框粗细"].Value == 10 && inputs["下边框粗细"].Value == 13,
                "External geometry changes refresh the native editor fields");
            inputs["左边框粗细"].Value = double.NaN;
            Check(settings.BorderThickness.Left == 10, "Clearing a native NumberBox preserves the saved value");
            inputs["左边框粗细"].Value = 10;

            settings.BorderBrush = new SolidColorBrush(Colors.Yellow);
            var image = await RenderAsync();
            var edge = PixelAt(image, 1, image.Height / 2);
            var corner = PixelAt(image, 0, 0);
            Check(edge.A == 255 && edge.R == 255 && edge.G == 255 && edge.B == 0,
                "A solid feature brush paints the native border pixels");
            Check(corner.A == 0, "The native asymmetric corner radius rounds the outer corner");

            // Confirm shared Border lets CornerRadius clip Background on the exact same instance.
            using (var sharedBackground = new BackgroundFeature())
            {
                sharedBackground.SetSettings(new BackgroundFeatureSettings { Background = new SolidColorBrush(Colors.Green) });
                sharedBackground.Attach(_presenter);
                Check(_presenter.Decorators.TryGetShared<Border>(DecoratorKeys.Border, out var sharedBorder)
                    && ReferenceEquals(sharedBorder, border),
                    "BackgroundFeature and BorderFeature share the exact same Border instance");
                var sharedImage = await RenderAsync();
                Check(PixelAt(sharedImage, 0, 0).A == 0,
                    "CornerRadius on the shared Border clips the dynamic Background");
            }

            settings.BorderBrush = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0.5),
                EndPoint = new Windows.Foundation.Point(1, 0.5),
                GradientStops =
                {
                    new GradientStop { Color = Colors.Red, Offset = 0 },
                    new GradientStop { Color = Colors.Blue, Offset = 1 }
                }
            };
            image = await RenderAsync();
            var left = PixelAt(image, 1, image.Height / 2);
            var right = PixelAt(image, image.Width - 2, image.Height / 2);
            Check(left.R > right.R && right.B > left.B, "The feature paints a native gradient across the outline");
            var brushEditor = Descendants(editor).OfType<OhMyLockScreen.Shared.Controls.UI.BrushEditControl>().Single();
            var replacementBrush = new SolidColorBrush(Colors.Yellow);
            brushEditor.Brush = replacementBrush;
            Check(ReferenceEquals(settings.BorderBrush, replacementBrush) && ReferenceEquals(border.BorderBrush, replacementBrush),
                "The native brush editor writes its replacement brush through the feature settings");
            await CaptureAsync(root, "border-editor.png");
            scroll.ChangeView(null, scroll.ScrollableHeight, null, disableAnimation: true);
            await Task.Delay(100);
            await CaptureAsync(root, "border-geometry.png");

            settings.BorderBrush = null;
            image = await RenderAsync();
            Check(PixelAt(image, 1, image.Height / 2).A == 0, "Clearing the feature brush clears the native outline");
            root.Children.Remove(scroll);
            editor.TargetElement = null;
            await Task.Delay(100);
            settings.Padding = new Thickness(20);
            root.Children.Add(scroll);
            await Task.Delay(100);
            Check(inputs["左内边距"].Value == 20, "The native settings editor resumes notifications after reloading");

            root.Children.Remove(_presenter);
            await Task.Delay(100);
            Check(border.Child == null,
                "Unloading the native presenter detaches its shared border from the visual tree");
            root.Children.Insert(1, _presenter);
            await Task.Delay(100);
            _presenter.Content = new UserControl { Content = new TextBlock { Text = "边框预览" } };
            _presenter.UpdateLayout();
            await Task.Delay(100);
            Check(_presenter.Decorators.TryGetShared<Border>(DecoratorKeys.Border, out var reloaded)
                && ReferenceEquals(reloaded, border)
                && reloaded.Child != null
                && reloaded.Padding.Equals(new Thickness(20)),
                "A reloaded native presenter preserves the latest feature settings on its shared border");
            feature.Detach();
            Check(border.Padding.Equals(default(Thickness))
                && border.BorderBrush == null
                && border.BorderThickness.Equals(default(Thickness))
                && border.CornerRadius.Equals(default(CornerRadius))
                && !_presenter.Decorators.TryGetShared<Border>(DecoratorKeys.Border, out _),
                "Detaching the feature restores defaults and removes the shared border");
            root.Children.Remove(scroll);
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            yield return child;
            foreach (var descendant in Descendants(child))
            {
                yield return descendant;
            }
        }
    }

    private static Color PixelAt((byte[] Pixels, int Width, int Height) image, int x, int y)
    {
        var offset = (y * image.Width + x) * 4;
        return Color.FromArgb(image.Pixels[offset + 3], image.Pixels[offset + 2], image.Pixels[offset + 1], image.Pixels[offset]);
    }

    private static async Task CaptureAsync(FrameworkElement element, string name)
    {
        element.UpdateLayout();
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(element);
        var file = await ApplicationData.Current.LocalFolder.CreateFileAsync(name, CreationCollisionOption.ReplaceExisting);
        using var stream = await file.OpenAsync(FileAccessMode.ReadWrite);
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, (await bitmap.GetPixelsAsync()).ToArray());
        await encoder.FlushAsync();
    }

    private async Task ExpectPixelAsync(Color expected, string description)
    {
        var image = await RenderAsync();
        var actual = Pixel(image, image.Width - 3);
        Check(actual.A == expected.A && (expected.A == 0 || actual.R == expected.R && actual.G == expected.G && actual.B == expected.B),
            $"{description} (actual ARGB={actual.A},{actual.R},{actual.G},{actual.B})");
    }

    private async Task<(byte[] Pixels, int Width, int Height)> RenderAsync(ComponentPresenter? presenter = null)
    {
        var target = presenter ?? _presenter;
        target.UpdateLayout();
        await Task.Delay(100);
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(target);
        return ((await bitmap.GetPixelsAsync()).ToArray(), bitmap.PixelWidth, bitmap.PixelHeight);
    }

    private static Color Pixel((byte[] Pixels, int Width, int Height) image, int x)
    {
        var offset = ((image.Height - 3) * image.Width + x) * 4;
        return Color.FromArgb(image.Pixels[offset + 3], image.Pixels[offset + 2], image.Pixels[offset + 1], image.Pixels[offset]);
    }

    private void Check(bool condition, string description) => _report.Add((condition ? "PASS: " : "FAIL: ") + description);

    private sealed class PreviewSystemStatusSource : ISystemStatusSource
    {
        public IDisposable Watch(SystemStatusKind kind, Action<SystemStatusSnapshot> publish)
        {
            publish(kind switch
            {
                SystemStatusKind.Battery => new SystemStatusSnapshot { Availability = SystemStatusAvailability.Available, Percent = 100 },
                SystemStatusKind.Network => new SystemStatusSnapshot { Availability = SystemStatusAvailability.Available, NetworkKind = SystemNetworkKind.WiFi, NetworkName = "TestWiFi" },
                SystemStatusKind.Volume => new SystemStatusSnapshot { Availability = SystemStatusAvailability.Available, Percent = 50 },
                SystemStatusKind.Bluetooth => new SystemStatusSnapshot { Availability = SystemStatusAvailability.Available, ConnectedDeviceCount = 1 },
                _ => SystemStatusSnapshot.Unavailable
            });
            return NoopDisposable.Instance;
        }

        private sealed class NoopDisposable : IDisposable
        {
            public static readonly NoopDisposable Instance = new();
            public void Dispose() { }
        }
    }
}
