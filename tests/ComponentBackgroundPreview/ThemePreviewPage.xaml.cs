using System.Reflection;
using FluentIcons.Uwp;
using OhMyLockScreen.Controls.Components;
using OhMyLockScreen.Models.Features.Appearance;
using OhMyLockScreen.Models.Scene;
using OhMyLockScreen.Services;
using OhMyLockScreen.Services.Features.Appearance;
using OhMyLockScreen.Services.Media;
using OhMyLockScreen.Core;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Abstractions.Services.FeatureHost;
using OhMyLockScreen.Shared.Controls.MediaControls;
using OhMyLockScreen.Shared.Controls.Scene;
using OhMyLockScreen.Shared.Controls.UI;
using OhMyLockScreen.Shared.Controls.Weather;
using OhMyLockScreen.Shared.Models.FeatureHost;
using OhMyLockScreen.Shared.Models.Media;
using OhMyLockScreen.Shared.Models.Scene;
using OhMyLockScreen.Shared.Models.SystemStatus;
using OhMyLockScreen.Shared.Models.Weather;
using OhMyLockScreen.Shared.Services.Scene;
using OhMyLockScreen.ViewModels;
using Windows.Storage;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace ComponentBackgroundPreview;

public sealed partial class ThemePreviewPage : Page
{
    public ThemePreviewPage() => InitializeComponent();
}

public sealed partial class App
{
    private async void LaunchThemePreview()
    {
        var report = Path.Combine(ApplicationData.Current.LocalFolder.Path, "theme-report.txt");
        File.WriteAllText(report, "RUNNING");
        _report.Clear();
        try
        {
            var frame = new Frame { RequestedTheme = ElementTheme.Light };
            frame.Navigate(typeof(ThemePreviewPage));
            var page = (ThemePreviewPage)frame.Content;
            var scene = new SceneSettings();
            var text = IAppHost.GetRequiredService<ComponentRegistryService>().Find(TextComponent.Id)!;
            var first = text.CreateSettings();
            scene.Layers = [new LayerSettings { Children = [first, text.CreateSettings()] }];
            page.Surface.Scene = scene;
            var brightImage = await CreateSyntheticPreviewImageAsync("theme-bright.png", 356, 200);
            var darkImage = await CreateSyntheticPreviewImageAsync("theme-dark.png", 356, 200, dark: true);
            page.Card.Item = new SceneCardItem(Guid.NewGuid())
            {
                Name = "主题预览",
                Author = "示例作者",
                PreviewImageUri = brightImage
            };
            Window.Current.Content = frame;
            Window.Current.Activate();
            await Task.Delay(200);

            var sceneTheme = new FeatureInfo { Id = "omls.features.appearance.theme", Settings = new ThemeFeatureSettings() };
            var service = IAppHost.GetRequiredService<IFeatureService>();
            var editor = service.CreateSettingsControl(sceneTheme)!;
            page.EditorHost.Content = editor;
            page.UpdateLayout();
            var picker = FindDropVisual<ComboBox>(editor)!;
            Check(picker.SelectedIndex == 0, "Theme editor starts at Default");
            var texts = Descendants(page.Surface).OfType<TextComponent>().Select(control => (TextBlock)control.Content).ToArray();
            Check(texts.Length == 2 && texts.All(t => ((SolidColorBrush)t.Foreground).Color.R > 200)
                && page.Surface.ActualTheme == ElementTheme.Dark, "A scene in a light page initially renders light text on its dark theme");
            scene.Features.Add(sceneTheme);
            picker.SelectedIndex = 1;
            await Task.Delay(100);
            Check(sceneTheme.GetSettings<ThemeFeatureSettings>().RequestedTheme == ElementTheme.Light
                && page.Surface.ActualTheme == ElementTheme.Light && texts.All(t => ((SolidColorBrush)t.Foreground).Color.R < 80),
                "Picking Light overrides the scene and darkens its default text");
            first.Features.Add(new FeatureInfo { Id = sceneTheme.Id, Settings = new ThemeFeatureSettings { RequestedTheme = ElementTheme.Dark } });
            await Task.Delay(100);
            Check(texts.Count(t => t.ActualTheme == ElementTheme.Dark) == 1 && page.Surface.ActualTheme == ElementTheme.Light,
                "A component override affects only its subtree");
            sceneTheme.IsEnabled = false;
            await Task.Delay(100);
            Check(page.Surface.RequestedTheme == ElementTheme.Dark && texts.All(t => t.ActualTheme == ElementTheme.Dark),
                "Disabling the scene override restores its original dark theme");

            foreach (var theme in new[] { ElementTheme.Light, ElementTheme.Dark })
            {
                frame.RequestedTheme = theme;
                await Task.Delay(120);
                var card = page.Card;
                card.SetInteractionStateForTesting(isPointerOver: true, isPressed: false, useTransitions: false);
                var button = (Button)card.FindName("EditButton");
                var light = theme == ElementTheme.Light;
                var tint = card.BackdropBrush.TintColor;
                Check(page.ActualTheme == theme && card.HeaderOverlayElement.ActualTheme == theme && button.ActualTheme == theme
                    && tint.A == 0xA3 && tint.R == (light ? 255 : 0)
                    && (((SolidColorBrush)button.Foreground).Color.R < 80) == light, $"Card overlay and actions follow the {theme} host");
                foreach (var image in new[] { brightImage, darkImage })
                {
                    card.Item.PreviewImageUri = image;
                    await Task.Delay(150);
                    await CaptureAsync(card, $"card-{theme}-{Path.GetFileName(image.LocalPath)}");
                }
                using var feature = new ThemeFeature();
                feature.SetSettings(new ThemeFeatureSettings { RequestedTheme = light ? ElementTheme.Dark : ElementTheme.Light });
                feature.Attach(button);
                Check(button.ActualTheme != theme && card.ActualTheme == theme, "An ordinary button supports an independent override");
                feature.Detach();
                Check(button.ActualTheme == theme, "Detaching restores the inherited button theme");
                var showing = page.Dialog.ShowAsync();
                await Task.Delay(180);
                Check(page.Dialog.ActualTheme == theme, $"Dialog follows the {theme} host");
                page.Dialog.Hide();
                await showing;
            }
            File.WriteAllLines(report, _report);
        }
        catch (Exception exception)
        {
            File.WriteAllLines(report, _report.Append("FAIL: " + exception));
        }
        finally
        {
            Exit();
        }
    }

    private async void LaunchLightColdStartThemePreview()
    {
        var report = Path.Combine(ApplicationData.Current.LocalFolder.Path, "theme-light-cold-start-report.txt");
        File.WriteAllText(report, "RUNNING");
        _report.Clear();
        MediaStateService? mediaService = null;
        try
        {
            Check(RequestedTheme == ApplicationTheme.Light, $"App cold-started in Light theme (actual={RequestedTheme})");

            mediaService = IAppHost.GetRequiredService<MediaStateService>();
            var mediaSource = IAppHost.GetRequiredService<PreviewMediaSource>();
            var settingsService = IAppHost.GetRequiredService<SettingsService>();
            var weatherService = IAppHost.GetRequiredService<WeatherService>();
            await mediaService.StartAsync(default);
            mediaSource.Current = mediaService.Placeholder with
            {
                CanPlayPause = true,
                CanPrevious = true,
                CanNext = true,
                CanSeek = true
            };
            mediaSource.Notify();
            var location = (settingsService.Settings.WeatherLocation ?? new WeatherLocation()).Query;
            settingsService.Settings.LastWeatherInfo = new WeatherReading(
                new WeatherSummary("北京", "8", "18℃", "80%", "10 km/h", "38", "1012 hPa", "18℃", DateTimeOffset.UtcNow, "90"),
                [new WeatherAlert("大风", "大风蓝色预警", "示例", DateTimeOffset.UtcNow, null, false, "蓝色")],
                15,
                location);
            weatherService.IsWeatherRefreshed = true;
            await Task.Delay(80);

            var frame = new Frame();
            var toastHost = new WindowToastHost(Window.Current, frame);
            Window.Current.Content = toastHost;
            frame.Navigate(typeof(LightColdStartEditorPage));
            var page = (LightColdStartEditorPage)frame.Content;
            Window.Current.Activate();
            await Task.Delay(250);

            var registry = IAppHost.GetRequiredService<ComponentRegistryService>();
            var textSettings = registry.Find(TextComponent.Id)!.CreateSettings();
            var mediaLiteWithFgSettings = new ComponentSettings
            {
                Id = MediaComponent.Id,
                Settings = new MediaComponentSettings { Variant = MediaVariant.Lite, HideWhenNoMedia = true },
                Features =
                [
                    new FeatureInfo
                    {
                        Id = "omls.features.appearance.foreground",
                        Settings = new ForegroundFeatureSettings { Foreground = new SolidColorBrush(Colors.White) }
                    }
                ]
            };
            var mediaLiteNoFgSettings = new ComponentSettings
            {
                Id = MediaComponent.Id,
                Settings = new MediaComponentSettings { Variant = MediaVariant.Lite, HideWhenNoMedia = true }
            };
            var mediaFullNoFgSettings = new ComponentSettings
            {
                Id = MediaComponent.Id,
                Settings = new MediaComponentSettings { Variant = MediaVariant.Full, HideWhenNoMedia = true }
            };
            var mediaIconOnlySettings = new ComponentSettings
            {
                Id = MediaComponent.Id,
                Settings = new MediaComponentSettings { Variant = MediaVariant.IconOnly }
            };
            var standaloneControllerSettings = new ComponentSettings
            {
                Id = MediaControllerComponent.Id,
                Settings = new MediaControllerComponentSettings { Action = MediaAction.PlayPause, HideWhenNoMedia = false }
            };
            var standaloneProgressSettings = new ComponentSettings
            {
                Id = MediaProgressComponent.Id,
                Settings = new MediaProgressComponentSettings { HideWhenNoMedia = false }
            };
            var weatherConditionSettings = new ComponentSettings
            {
                Id = WeatherComponent.Id,
                Settings = new WeatherComponentSettings
                {
                    ShowSummary = true,
                    SummaryKind = WeatherSummaryKind.Condition,
                    ShowAlerts = true,
                    AlertTextMode = WeatherAlertTextMode.Always,
                    ShowRainTime = true
                }
            };
            var weatherAqiSettings = new ComponentSettings
            {
                Id = WeatherComponent.Id,
                Settings = new WeatherComponentSettings
                {
                    ShowSummary = true,
                    SummaryKind = WeatherSummaryKind.AirQuality,
                    ShowAlerts = false,
                    ShowRainTime = false
                }
            };
            var systemStatusSettings = new ComponentSettings
            {
                Id = SystemStatusComponent.Id,
                Settings = new SystemStatusComponentSettings { Kind = SystemStatusKind.Battery, ShowIcon = true, ShowText = true }
            };

            var scene = new SceneSettings
            {
                Layers =
                [
                    new LayerSettings
                    {
                        Kind = LayoutKind.StackPanel,
                        Orientation = Orientation.Vertical,
                        Spacing = 6,
                        Children =
                        [
                            textSettings,
                            mediaLiteWithFgSettings,
                            mediaLiteNoFgSettings,
                            mediaFullNoFgSettings,
                            mediaIconOnlySettings,
                            standaloneControllerSettings,
                            standaloneProgressSettings,
                            weatherConditionSettings,
                            weatherAqiSettings,
                            systemStatusSettings
                        ]
                    }
                ]
            };
            page.EditorPresenter.Scene = scene;
            page.HomePanel.Visibility = Visibility.Visible;
            page.ComponentPanels.Visibility = Visibility.Visible;
            page.BackgroundPanel.Visibility = Visibility.Visible;
            page.UpdateLayout();
            await Task.Delay(250);

            _report.Add($"INFO: Page={page.ActualTheme}, Req={page.RequestedTheme}, Bg={DescribeBrush(page.Background)}, Fg={DescribeBrush(page.Foreground)}");
            _report.Add($"INFO: TitleFg={DescribeBrush(page.TitleText.Foreground)}, SettingsFg={DescribeBrush(page.SettingsButton.Foreground)}");
            _report.Add($"INFO: HomePanel theme={page.HomePanel.ActualTheme}, Bg={DescribeBrush(page.HomePanel.Background)}, Border={DescribeBrush(page.HomePanel.BorderBrush)}, HeaderFg={DescribeBrush(page.HomeHeader.Foreground)}, BtnFg={DescribeBrush(page.HomeButton.Foreground)}, TextBoxFg={DescribeBrush(page.HomeTextBox.Foreground)}");
            _report.Add($"INFO: LeftPanelBg={DescribeBrush(page.ComponentLeftPanel.Background)}, RightPanelBg={DescribeBrush(page.ComponentRightPanel.Background)}, TreeHeaderFg={DescribeBrush(page.TreeHeader.Foreground)}, AddBtnFg={DescribeBrush(page.AddFeatureButton.Foreground)}");
            _report.Add($"INFO: BackgroundPanelBg={DescribeBrush(page.BackgroundPanel.Background)}, BackgroundHeaderFg={DescribeBrush(page.BackgroundHeader.Foreground)}");
            _report.Add($"INFO: EditorPresenter theme={page.EditorPresenter.ActualTheme}, req={page.EditorPresenter.RequestedTheme}");

            Check(page.ActualTheme == ElementTheme.Light && page.RequestedTheme == ElementTheme.Default,
                $"Editor page inherits default Light theme (actual={page.ActualTheme}, requested={page.RequestedTheme})");
            Check(IsLightSolidSurface(page.Background), $"Editor page background is Light ({DescribeBrush(page.Background)})");
            Check(IsDarkTextBrush(page.Foreground), $"Editor page foreground is Light-theme dark text ({DescribeBrush(page.Foreground)})");
            Check(IsDarkTextBrush(page.TitleText.Foreground) && IsDarkTextBrush(page.SettingsButton.Foreground),
                $"Top navigation title and settings button use dark foregrounds (title={DescribeBrush(page.TitleText.Foreground)}, settings={DescribeBrush(page.SettingsButton.Foreground)})");

            Check(page.HomePanel.ActualTheme == ElementTheme.Light,
                $"HomePanel ActualTheme is Light (actual={page.HomePanel.ActualTheme})");
            Check(IsLightAcrylicSurface(page.HomePanel.Background),
                $"HomePanel Background uses Light AcrylicInAppFillColorDefaultBrush ({DescribeBrush(page.HomePanel.Background)})");
            Check(IsLightFlyoutBorder(page.HomePanel.BorderBrush),
                $"HomePanel BorderBrush uses Light SurfaceStrokeColorFlyoutBrush ({DescribeBrush(page.HomePanel.BorderBrush)})");
            Check(IsDarkTextBrush(page.HomeHeader.Foreground)
                && IsDarkTextBrush(page.HomeButton.Foreground)
                && IsDarkTextBrush(page.HomeTextBox.Foreground),
                $"HomePanel header, button and TextBox use dark foregrounds (header={DescribeBrush(page.HomeHeader.Foreground)}, btn={DescribeBrush(page.HomeButton.Foreground)}, box={DescribeBrush(page.HomeTextBox.Foreground)})");

            Check(IsLightSolidSurface(page.ComponentLeftPanel.Background),
                $"ComponentLeftPanel uses Light SystemControlBackgroundChromeMediumLowBrush ({DescribeBrush(page.ComponentLeftPanel.Background)})");
            Check(IsLightSolidSurface(page.ComponentRightPanel.Background),
                $"ComponentRightPanel uses Light SystemControlBackgroundChromeMediumLowBrush ({DescribeBrush(page.ComponentRightPanel.Background)})");
            Check(IsDarkTextBrush(page.TreeHeader.Foreground) && IsDarkTextBrush(page.AddFeatureButton.Foreground),
                $"Component panel header and AddFeature button use dark foregrounds (tree={DescribeBrush(page.TreeHeader.Foreground)}, add={DescribeBrush(page.AddFeatureButton.Foreground)})");

            Check(IsLightAcrylicSurface(page.BackgroundPanel.Background),
                $"BackgroundPanel uses Light AcrylicInAppFillColorDefaultBrush ({DescribeBrush(page.BackgroundPanel.Background)})");
            Check(IsDarkTextBrush(page.BackgroundHeader.Foreground),
                $"BackgroundPanel header uses dark foreground ({DescribeBrush(page.BackgroundHeader.Foreground)})");

            var textBlocks = Descendants(page.EditorPresenter).OfType<TextComponent>().Select(control => (TextBlock)control.Content).ToArray();
            Check(page.EditorPresenter.ActualTheme == ElementTheme.Dark
                && page.EditorPresenter.RequestedTheme == ElementTheme.Dark
                && textBlocks.Length == 1
                && IsLightTextBrush(textBlocks[0].Foreground),
                $"EditorPresenter stays Dark with light component text (actual={page.EditorPresenter.ActualTheme}, req={page.EditorPresenter.RequestedTheme}, fg={DescribeBrush(textBlocks.FirstOrDefault()?.Foreground)})");

            var presenters = Descendants(page.EditorPresenter).OfType<ComponentPresenter>().ToArray();
            ComponentPresenter PresenterFor(ComponentSettings settings) =>
                presenters.First(p => ReferenceEquals(p.Settings, settings));

            var liteWithFg = (MediaComponent)PresenterFor(mediaLiteWithFgSettings).Content!;
            var liteNoFg = (MediaComponent)PresenterFor(mediaLiteNoFgSettings).Content!;
            var fullNoFg = (MediaComponent)PresenterFor(mediaFullNoFgSettings).Content!;
            var iconOnly = (MediaComponent)PresenterFor(mediaIconOnlySettings).Content!;
            var standaloneCtrl = (MediaControllerComponent)PresenterFor(standaloneControllerSettings).Content!;
            var standaloneProg = (MediaProgressComponent)PresenterFor(standaloneProgressSettings).Content!;
            var weatherCond = (WeatherComponent)PresenterFor(weatherConditionSettings).Content!;
            var weatherAqi = (WeatherComponent)PresenterFor(weatherAqiSettings).Content!;
            var sysStatus = (SystemStatusComponent)PresenterFor(systemStatusSettings).Content!;

            var allComponents = new FrameworkElement[]
            {
                liteWithFg, liteNoFg, fullNoFg, iconOnly, standaloneCtrl, standaloneProg, weatherCond, weatherAqi, sysStatus
            };
            Check(presenters.All(p => p.ActualTheme == ElementTheme.Dark)
                && allComponents.All(c => c.ActualTheme == ElementTheme.Dark),
                $"All ComponentPresenters and component roots have Dark ActualTheme ({string.Join(", ", allComponents.Select(c => $"{c.GetType().Name}={c.ActualTheme}"))})");

            async Task InspectControllersAsync(string label, FrameworkElement host)
            {
                var controllers = Descendants(host).OfType<MediaController>().ToArray();
                Check(controllers.Length > 0, $"{label} contains MediaController instances (count={controllers.Length})");
                foreach (var controller in controllers)
                {
                    var button = Descendants(controller).OfType<Button>().First();
                    var cp = Descendants(button).OfType<ContentPresenter>().FirstOrDefault(x => x.Name == "ContentPresenter")
                        ?? Descendants(button).OfType<ContentPresenter>().First();
                    var icon = Descendants(controller).OfType<ViewFluentIcon>().First();
                    await WaitForMediaThreadingAsync(
                        () => button.IsEnabled && IsOpaqueLightTextBrush(icon.Foreground),
                        $"{label}[{controller.Action}] enabled icon foreground");
                    _report.Add($"INFO: {label}[{controller.Action}] theme={controller.ActualTheme}, btnTheme={button.ActualTheme}, enabled={button.IsEnabled}, ctrlFg={DescribeBrush(controller.Foreground)}, btnFg={DescribeBrush(button.Foreground)}, btnBg={DescribeBrush(button.Background)}, cpFg={DescribeBrush(cp.Foreground)}, iconFg={DescribeBrush(icon.Foreground)}");
                    Check(controller.ActualTheme == ElementTheme.Dark
                        && button.ActualTheme == ElementTheme.Dark
                        && IsOpaqueLightTextBrush(button.Foreground)
                        && IsOpaqueLightTextBrush(cp.Foreground)
                        && IsOpaqueLightTextBrush(icon.Foreground),
                        $"{label}[{controller.Action}] button & ContentPresenter keep Dark theme opaque light foreground (btnFg={DescribeBrush(button.Foreground)}, cpFg={DescribeBrush(cp.Foreground)}, iconFg={DescribeBrush(icon.Foreground)})");
                    Check(button.Background is SolidColorBrush { Color.A: 0 }
                        && cp.Background is SolidColorBrush { Color.A: 0 },
                        $"{label}[{controller.Action}] button background is transparent (btnBg={DescribeBrush(button.Background)}, cpBg={DescribeBrush(cp.Background)})");
                }
            }

            await InspectControllersAsync("Media(Lite+Fg)", liteWithFg);
            await InspectControllersAsync("Media(Lite)", liteNoFg);
            await InspectControllersAsync("Media(Full)", fullNoFg);
            await InspectControllersAsync("MediaController(Standalone)", standaloneCtrl);

            var iconOnlyGlyph = Descendants(iconOnly).OfType<FluentIcon>().First();
            _report.Add($"INFO: Media(IconOnly) theme={iconOnlyGlyph.ActualTheme}, fg={DescribeBrush(iconOnlyGlyph.Foreground)}");
            Check(iconOnlyGlyph.ActualTheme == ElementTheme.Dark && IsLightTextBrush(iconOnlyGlyph.Foreground),
                $"Media(IconOnly) FluentIcon keeps Dark theme light foreground (theme={iconOnlyGlyph.ActualTheme}, fg={DescribeBrush(iconOnlyGlyph.Foreground)})");

            void InspectSlider(string label, FrameworkElement host)
            {
                var progressBar = host as MediaProgressBar ?? Descendants(host).OfType<MediaProgressBar>().First();
                var slider = Descendants(progressBar).OfType<Slider>().First();
                var trackRects = Descendants(slider).OfType<Windows.UI.Xaml.Shapes.Rectangle>()
                    .Select(r => $"{r.Name}:{DescribeBrush(r.Fill)}")
                    .ToArray();
                _report.Add($"INFO: {label} progress theme={progressBar.ActualTheme}, sliderTheme={slider.ActualTheme}, fg={DescribeBrush(slider.Foreground)}, rects=[{string.Join(", ", trackRects)}]");
                var trackRect = Descendants(slider).OfType<Windows.UI.Xaml.Shapes.Rectangle>().FirstOrDefault(r => r.Name == "HorizontalTrackRect");
                Check(slider.ActualTheme == ElementTheme.Dark
                    && (trackRect?.Fill is not SolidColorBrush trackBrush || trackBrush.Color.R > 128),
                    $"{label} Slider uses Dark theme track/theme (theme={slider.ActualTheme}, track={DescribeBrush(trackRect?.Fill)})");
            }

            InspectSlider("Media(Full)", fullNoFg);
            InspectSlider("MediaProgress(Standalone)", standaloneProg);

            // Inspect WeatherComponent in editing mode (Condition "1" sample, AQI "38", alert, rain pill)
            var alertBadge = Descendants(weatherCond).OfType<WeatherAlertBadge>().First();
            var alertPill = (Border)alertBadge.Content;
            var rainPill = ((StackPanel)weatherCond.Content).Children.OfType<Border>().First();
            var aqiIcon = Descendants(weatherAqi).OfType<ViewFluentIcon>().First();
            _report.Add($"INFO: WeatherCond theme={weatherCond.ActualTheme}, alertTheme={alertBadge.ActualTheme}, alertPillBg={DescribeBrush(alertPill.Background)}, rainBorder={DescribeBrush(rainPill.BorderBrush)}, rainBg={DescribeBrush(rainPill.Background)}");
            _report.Add($"INFO: WeatherAqi theme={weatherAqi.ActualTheme}, iconFg={DescribeBrush(aqiIcon.Foreground)}");
            Check(alertBadge.ActualTheme == ElementTheme.Dark
                && alertPill.Background is AcrylicBrush alertAcrylic && alertAcrylic.TintColor.R < 80,
                $"WeatherAlertBadge pill uses Dark Acrylic tint ({DescribeBrush(alertPill.Background)})");
            Check(rainPill.BorderBrush is SolidColorBrush rainBorderBrush && rainBorderBrush.Color == Colors.DeepSkyBlue,
                $"WeatherComponent rain pill BorderBrush uses Dark DeepSkyBlue ({DescribeBrush(rainPill.BorderBrush)})");
            Check(aqiIcon.Foreground is SolidColorBrush aqiBrush && aqiBrush.Color == Colors.MediumSeaGreen,
                $"WeatherComponent AQI 38 icon uses Dark MediumSeaGreen ({DescribeBrush(aqiIcon.Foreground)})");

            var statusIcon = Descendants(sysStatus).OfType<ViewFluentIcon>().First();
            var statusText = Descendants(sysStatus).OfType<TextBlock>().First();
            _report.Add($"INFO: SystemStatus theme={sysStatus.ActualTheme}, iconFg={DescribeBrush(statusIcon.Foreground)}, textFg={DescribeBrush(statusText.Foreground)}");
            Check(sysStatus.ActualTheme == ElementTheme.Dark
                && IsLightTextBrush(statusIcon.Foreground)
                && IsLightTextBrush(statusText.Foreground),
                $"SystemStatusComponent keeps Dark theme light foregrounds (icon={DescribeBrush(statusIcon.Foreground)}, text={DescribeBrush(statusText.Foreground)})");

            // Check disabled MediaController state when no session is active
            mediaSource.Current = MediaState.Empty;
            mediaSource.Notify();
            await Task.Delay(120);
            var disabledCtrl = Descendants(liteWithFg).OfType<MediaController>().First();
            var disabledBtn = Descendants(disabledCtrl).OfType<Button>().First();
            var disabledCp = Descendants(disabledBtn).OfType<ContentPresenter>().FirstOrDefault(x => x.Name == "ContentPresenter")
                ?? Descendants(disabledBtn).OfType<ContentPresenter>().First();
            _report.Add($"INFO: Media(Lite+Fg) Disabled state: enabled={disabledBtn.IsEnabled}, cpFg={DescribeBrush(disabledCp.Foreground)}");
            Check(!disabledBtn.IsEnabled && IsLightTextBrush(disabledCp.Foreground),
                $"Disabled MediaController inside Dark scene uses Dark-theme light-alpha disabled foreground (cpFg={DescribeBrush(disabledCp.Foreground)})");

            mediaSource.Current = mediaService.Placeholder with
            {
                CanPlayPause = true,
                CanPrevious = true,
                CanNext = true,
                CanSeek = true
            };
            mediaSource.Notify();
            await Task.Delay(120);
            _report.Add($"INFO: Media(Lite+Fg) Re-enabled state: enabled={disabledBtn.IsEnabled}, cpFg={DescribeBrush(disabledCp.Foreground)}");
            Check(disabledBtn.IsEnabled && IsOpaqueLightTextBrush(disabledCp.Foreground),
                $"Re-enabled MediaController restores opaque light foreground (cpFg={DescribeBrush(disabledCp.Foreground)})");

            // Check WeatherComponent runtime rainy icon ("8" = 中雨) via WeatherVisuals.Pack
            page.EditorPresenter.IsEditing = false;
            await Task.Delay(120);
            var rainPackViewbox = Descendants(weatherCond).OfType<Viewbox>().First();
            var rainPackPresenter = (ContentControl)rainPackViewbox.Child;
            _report.Add($"INFO: WeatherCond runtime rainy icon theme={rainPackPresenter.ActualTheme}, fg={DescribeBrush(rainPackPresenter.Foreground)}");
            Check(rainPackPresenter.Foreground is SolidColorBrush packRainBrush && packRainBrush.Color == Colors.DeepSkyBlue,
                $"WeatherComponent runtime rainy icon uses Dark DeepSkyBlue ({DescribeBrush(rainPackPresenter.Foreground)})");
            page.EditorPresenter.IsEditing = true;
            await Task.Delay(100);

            var service = IAppHost.GetRequiredService<IFeatureService>();
            var shadowFeature = new FeatureInfo
            {
                Id = ShadowFeature.Id,
                Settings = new ShadowFeatureSettings()
            };
            var shadowEditor = service.CreateSettingsControl(shadowFeature)!;
            page.InspectorHost.Content = shadowEditor;
            page.UpdateLayout();
            await Task.Delay(100);
            var shadowTexts = Descendants(shadowEditor).OfType<TextBlock>().ToArray();
            var shadowLabel = shadowTexts.First(tb => tb.Text == "颜色");
            var shadowAxisLabel = shadowTexts.First(tb => tb.Text == "水平偏移");
            var shadowBorders = Descendants(shadowEditor).OfType<Border>().Where(b => b.BorderBrush != null).ToArray();
            var shadowSwatchBorder = shadowBorders[0];
            var shadowDivider = Descendants(shadowEditor).OfType<Windows.UI.Xaml.Shapes.Rectangle>().First(r => r.Height == 1);
            var nonDarkTexts = string.Join(", ", shadowTexts
                .Where(tb => !IsDarkTextBrush(tb.Foreground))
                .Select(tb => $"'{tb.Text}'={DescribeBrush(tb.Foreground)}"));
            var nonLightBorders = string.Join(", ", shadowBorders
                .Where(b => !IsLightControlBorder(b.BorderBrush))
                .Select(b => $"{b.Name}:{DescribeBrush(b.BorderBrush)}"));
            _report.Add($"INFO: ShadowEditor theme={shadowEditor.ActualTheme}, label={DescribeBrush(shadowLabel.Foreground)}, axis={DescribeBrush(shadowAxisLabel.Foreground)}, swatchBorder={DescribeBrush(shadowSwatchBorder.BorderBrush)}, divider={DescribeBrush(shadowDivider.Fill)}, otherTexts=[{nonDarkTexts}], otherBorders=[{nonLightBorders}]");
            Check(shadowEditor.ActualTheme == ElementTheme.Light
                && IsDarkTextBrush(shadowLabel.Foreground)
                && IsDarkTextBrush(shadowAxisLabel.Foreground)
                && IsLightFlyoutBorder(shadowSwatchBorder.BorderBrush)
                && IsLightFlyoutBorder(shadowDivider.Fill),
                $"Dynamically created ShadowSettingsControl inherits Light theme and Light brushes (theme={shadowEditor.ActualTheme}, border={DescribeBrush(shadowSwatchBorder.BorderBrush)}, divider={DescribeBrush(shadowDivider.Fill)})");

            var weatherCondThemeEvents = 0;
            var weatherRootThemeEvents = 0;
            weatherCond.ActualThemeChanged += (_, _) => weatherCondThemeEvents++;
            ((FrameworkElement)weatherCond.Content).ActualThemeChanged += (_, _) => weatherRootThemeEvents++;
            var privateLoadedField = typeof(WeatherComponent).GetField("_loaded", BindingFlags.Instance | BindingFlags.NonPublic);
            var sceneTheme = new FeatureInfo
            {
                Id = "omls.features.appearance.theme",
                Settings = new ThemeFeatureSettings { RequestedTheme = ElementTheme.Light }
            };
            scene.Features.Add(sceneTheme);
            await Task.Delay(120);
            var liteNoFgController = Descendants(liteNoFg).OfType<MediaController>().First();
            var liteNoFgControllerBtn = Descendants(liteNoFgController).OfType<Button>().First();
            var liteNoFgControllerCp = Descendants(liteNoFgControllerBtn).OfType<ContentPresenter>().First();
            var aqiLightBrush = Descendants(weatherAqi).OfType<ViewFluentIcon>().First().Foreground;
            var rainLightBorder = ((StackPanel)weatherCond.Content).Children.OfType<Border>().First().BorderBrush;
            var alertLightPill = ((Border)Descendants(weatherCond).OfType<WeatherAlertBadge>().First().Content).Background;
            var privateLoadedLight = privateLoadedField?.GetValue(weatherCond);
            _report.Add($"INFO: After ThemeFeature=Light: presenter={page.EditorPresenter.ActualTheme}, textFg={DescribeBrush(textBlocks[0].Foreground)}, weatherCondTheme={weatherCond.ActualTheme}, weatherCondLoaded={weatherCond.IsLoaded}, privateLoaded={privateLoadedLight}, condThemeEvents={weatherCondThemeEvents}, rootThemeEvents={weatherRootThemeEvents}, weatherAqiTheme={weatherAqi.ActualTheme}, ctrlTheme={liteNoFgController.ActualTheme}, ctrlSelfFg={DescribeBrush(liteNoFgController.Foreground)}, btnFg={DescribeBrush(liteNoFgControllerBtn.Foreground)}, cpFg={DescribeBrush(liteNoFgControllerCp.Foreground)}, aqi={DescribeBrush(aqiLightBrush)}, rain={DescribeBrush(rainLightBorder)}, alert={DescribeBrush(alertLightPill)}");
            Check(page.EditorPresenter.ActualTheme == ElementTheme.Light
                && IsDarkTextBrush(textBlocks[0].Foreground)
                && IsDarkTextBrush(liteNoFgControllerBtn.Foreground)
                && IsDarkTextBrush(liteNoFgControllerCp.Foreground)
                && aqiLightBrush is SolidColorBrush aqiLightSolid && aqiLightSolid.Color == Colors.ForestGreen
                && rainLightBorder is SolidColorBrush rainLightSolid && rainLightSolid.Color == Colors.Blue
                && alertLightPill is AcrylicBrush alertLightAcrylic && alertLightAcrylic.TintColor.R > 200,
                $"Adding Light ThemeFeature switches EditorPresenter & child components to Light (actual={page.EditorPresenter.ActualTheme}, ctrlFg={DescribeBrush(liteNoFgControllerBtn.Foreground)}, aqi={DescribeBrush(aqiLightBrush)}, rain={DescribeBrush(rainLightBorder)}, alert={DescribeBrush(alertLightPill)})");

            sceneTheme.IsEnabled = false;
            await Task.Delay(120);
            var aqiRestoredBrush = Descendants(weatherAqi).OfType<ViewFluentIcon>().First().Foreground;
            var rainRestoredBorder = ((StackPanel)weatherCond.Content).Children.OfType<Border>().First().BorderBrush;
            var alertRestoredPill = ((Border)Descendants(weatherCond).OfType<WeatherAlertBadge>().First().Content).Background;
            Check(page.EditorPresenter.RequestedTheme == ElementTheme.Dark
                && page.EditorPresenter.ActualTheme == ElementTheme.Dark
                && IsLightTextBrush(textBlocks[0].Foreground)
                && IsOpaqueLightTextBrush(liteNoFgControllerBtn.Foreground)
                && IsOpaqueLightTextBrush(liteNoFgControllerCp.Foreground)
                && aqiRestoredBrush is SolidColorBrush aqiRestoredSolid && aqiRestoredSolid.Color == Colors.MediumSeaGreen
                && rainRestoredBorder is SolidColorBrush rainRestoredSolid && rainRestoredSolid.Color == Colors.DeepSkyBlue
                && alertRestoredPill is AcrylicBrush alertRestoredAcrylic && alertRestoredAcrylic.TintColor.R < 80
                && page.HomePanel.ActualTheme == ElementTheme.Light
                && IsLightAcrylicSurface(page.HomePanel.Background),
                $"Disabling ThemeFeature restores Dark EditorPresenter and component colors while keeping editor panels Light (presenter={page.EditorPresenter.ActualTheme}, ctrlFg={DescribeBrush(liteNoFgControllerBtn.Foreground)}, cpFg={DescribeBrush(liteNoFgControllerCp.Foreground)}, aqi={DescribeBrush(aqiRestoredBrush)}, rain={DescribeBrush(rainRestoredBorder)}, alert={DescribeBrush(alertRestoredPill)})");

            frame.Navigate(typeof(LightColdStartSecondaryPage));
            await Task.Delay(150);
            var secondary = (LightColdStartSecondaryPage)frame.Content;
            Check(secondary.ActualTheme == ElementTheme.Light
                && IsLightSolidSurface(secondary.Background)
                && IsDarkTextBrush(secondary.Foreground)
                && IsDarkTextBrush(secondary.SecondaryText.Foreground)
                && IsLightAcrylicSurface(secondary.AcrylicBorder.Background)
                && IsLightSolidSurface(secondary.ChromeBorder.Background),
                $"Secondary page after ScenePresenter stays Light (theme={secondary.ActualTheme}, acrylic={DescribeBrush(secondary.AcrylicBorder.Background)}, chrome={DescribeBrush(secondary.ChromeBorder.Background)})");

            frame.GoBack();
            await Task.Delay(150);
            var cached = (LightColdStartEditorPage)frame.Content;
            Check(ReferenceEquals(cached, page)
                && cached.ActualTheme == ElementTheme.Light
                && IsLightAcrylicSurface(cached.HomePanel.Background)
                && IsLightSolidSurface(cached.ComponentLeftPanel.Background)
                && IsLightSolidSurface(cached.ComponentRightPanel.Background)
                && IsLightAcrylicSurface(cached.BackgroundPanel.Background)
                && cached.EditorPresenter.ActualTheme == ElementTheme.Dark,
                $"Cached LightColdStartEditorPage keeps Light panels and Dark EditorPresenter after GoBack (home={DescribeBrush(cached.HomePanel.Background)}, left={DescribeBrush(cached.ComponentLeftPanel.Background)}, presenter={cached.EditorPresenter.ActualTheme})");

            File.WriteAllLines(report, _report);
        }
        catch (Exception exception)
        {
            File.WriteAllLines(report, _report.Append("FAIL: " + exception));
        }
        finally
        {
            if (mediaService != null)
            {
                await mediaService.StopAsync(default);
            }
            Exit();
        }
    }

    private static bool IsLightSolidSurface(Brush? brush) =>
        brush is SolidColorBrush solid && solid.Color.R > 200 && solid.Color.G > 200 && solid.Color.B > 200;

    private static bool IsLightAcrylicSurface(Brush? brush) =>
        brush is AcrylicBrush acrylic
        && acrylic.TintColor.R > 200 && acrylic.TintColor.G > 200 && acrylic.TintColor.B > 200
        && acrylic.FallbackColor.R > 200 && acrylic.FallbackColor.G > 200 && acrylic.FallbackColor.B > 200;

    private static bool IsDarkTextBrush(Brush? brush) =>
        brush is SolidColorBrush solid && solid.Color.R < 80 && solid.Color.G < 80 && solid.Color.B < 80;

    private static bool IsLightTextBrush(Brush? brush) =>
        brush is SolidColorBrush solid && solid.Color.R > 200 && solid.Color.G > 200 && solid.Color.B > 200;

    private static bool IsOpaqueLightTextBrush(Brush? brush) =>
        brush is SolidColorBrush solid && solid.Color.A >= 200 && solid.Color.R > 200 && solid.Color.G > 200 && solid.Color.B > 200;

    private static bool IsLightFlyoutBorder(Brush? brush) =>
        brush is SolidColorBrush solid && solid.Color.R < 80 && solid.Color.G < 80 && solid.Color.B < 80 && solid.Color.A <= 0x20;

    private static bool IsLightControlBorder(Brush? brush) =>
        brush is SolidColorBrush solid && solid.Color.R < 80 && solid.Color.G < 80 && solid.Color.B < 80;

    private static string DescribeBrush(Brush? brush) => brush switch
    {
        null => "<null>",
        SolidColorBrush solid => $"Solid({FormatColor(solid.Color)})",
        AcrylicBrush acrylic => $"Acrylic(Tint={FormatColor(acrylic.TintColor)},Fallback={FormatColor(acrylic.FallbackColor)})",
        _ => brush.GetType().Name
    };

    private static string FormatColor(Color color) => $"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}";
}
