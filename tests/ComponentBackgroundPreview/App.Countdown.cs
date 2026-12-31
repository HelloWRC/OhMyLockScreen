using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OhMyLockScreen.Controls.Components;
using OhMyLockScreen.Models.Features.Appearance;
using OhMyLockScreen.Models.Scene;
using OhMyLockScreen.Services.FeatureHost;
using OhMyLockScreen.Services.Features.Appearance;
using OhMyLockScreen.Services.Scene;
using OhMyLockScreen.Core;
using OhMyLockScreen.Shared.Abstractions.Services.FeatureHost;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using OhMyLockScreen.Shared.Controls.Scene;
using OhMyLockScreen.Shared.Extensions.FeatureHost;
using OhMyLockScreen.Shared.Extensions.Scene;
using OhMyLockScreen.Shared.Helpers.UI;
using OhMyLockScreen.Shared.Models.FeatureHost;
using OhMyLockScreen.Shared.Services.Scene;
using Windows.Storage;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Muxc = Microsoft.UI.Xaml.Controls;

namespace ComponentBackgroundPreview;

public sealed partial class App
{
    private async void LaunchCountdownPreview()
    {
        try
        {
            var now = new DateTimeOffset(2026, 12, 13, 12, 0, 0, TimeSpan.FromHours(8));
            var time = new PreviewTimeProvider(now);
            IAppHost.Host = new HostBuilder().ConfigureServices(services =>
            {
                services.AddLogging();
                services.AddSingleton<TimeProvider>(time);
                services.AddSingleton<IFeatureService, FeatureService>();
                services.AddSingleton<IComponentsService, ComponentsService>();
                services.AddFeature<TextFeature>();
                services.AddFeature<FontFeature>();
                services.AddFeature<ForegroundFeature>();
                services.AddComponent<CountdownComponent, CountdownSettingsControl>();
            }).Build();

            var root = (StackPanel)((DataTemplate)Resources["CountdownPreview"]).LoadContent();
            var cases = (Grid)root.Children[0];
            var presenters = cases.Children.Cast<ComponentPresenter>().ToArray();
            var info = IAppHost.Host.Services.GetRequiredService<ComponentRegistryService>().Find(CountdownComponent.Id)!;
            var acrylic = new AcrylicBrush
            {
                BackgroundSource = AcrylicBackgroundSource.Backdrop,
                TintColor = Colors.White,
                TintOpacity = 0.8,
                FallbackColor = Colors.White
            };
            var foreground = new FeatureInfo
            {
                Id = "omls.features.appearance.foreground",
                Settings = new ForegroundFeatureSettings { Foreground = acrylic }
            };
            foreach (var presenter in presenters)
            {
                var model = info.CreateSettings();
                var settings = model.GetSettings<CountdownComponentSettings>();
                settings.StartTime = now.DateTime.AddDays(-14);
                settings.EndTime = now.DateTime.AddDays(14);
                settings.EventName = "XXX";
                settings.Multiline = Grid.GetRow(presenter) == 1;
                settings.ProgressMode = (CountdownProgressMode)Grid.GetColumn(presenter);
                if (presenter == presenters[0])
                {
                    model.Features.Add(foreground);
                }
                else if (presenter == presenters[4])
                {
                    presenter.Foreground = acrylic;
                }

                presenter.Settings = model;
            }

            var editorHost = (ScrollViewer)root.Children[1];
            var editor = IAppHost.Host.Services.GetRequiredService<IComponentsService>().CreateSettingsControl(presenters[4].Settings!)!;
            editorHost.Content = editor;
            Window.Current.Content = root;
            Window.Current.Activate();
            await WaitClockLayoutAsync(root, 600);
            await CaptureAsync(cases, "countdown-acrylic-start.png");
            var direct = (CountdownComponent)presenters[0].Content;
            var inheritedCountdown = (CountdownComponent)presenters[4].Content;
            await CheckCountdownAcrylicAsync(direct, "initial foreground feature");
            await CheckCountdownAcrylicAsync(inheritedCountdown, "initial inherited foreground");
            direct.Settings.Compact = true;
            await WaitClockLayoutAsync(root, 120);
            await CheckCountdownAcrylicAsync(direct, "compact");
            direct.Settings.Compact = false;
            direct.Settings.EmphasizeEventName = true;
            direct.Settings.EmphasizeCountdown = true;
            await WaitClockLayoutAsync(root, 120);
            await CheckCountdownAcrylicAsync(direct, "unaccented connectors");
            direct.Settings.EmphasizeEventName = false;
            direct.Settings.EmphasizeCountdown = false;
            await WaitClockLayoutAsync(root, 120);
            await CheckCountdownAcrylicAsync(direct, "restored foreground");
            presenters[0].Settings!.Features.Remove(foreground);
            presenters[4].ClearValue(ContentPresenter.ForegroundProperty);
            await WaitClockLayoutAsync(root, 150);
            await CaptureAsync(cases, "countdown.png");
            await CaptureAsync(editorHost, "countdown-editor.png");
            editorHost.ChangeView(null, editorHost.ScrollableHeight, null, true);
            await WaitClockLayoutAsync(root, 120);
            await CaptureAsync(editorHost, "countdown-editor-styles.png");

            foreach (var presenter in presenters)
            {
                var component = (CountdownComponent)presenter.Content;
                var settings = component.Settings;
                var value = (TextBlock)component.FindName("ValueText");
                var bar = (Muxc.ProgressBar)component.FindName("Bar");
                var ring = (Viewbox)component.FindName("Ring");
                var label = $"{settings.Multiline} {settings.ProgressMode}";
                Check(value.Text == "14天" && value.FontSize == (settings.Multiline ? 32 : 16)
                    && component.Progress == 50, $"{label} value '{value.Text}' at {value.FontSize}, {component.Progress}%");
                Check((bar.ActualWidth > 0) == (settings.ProgressMode == CountdownProgressMode.Bar)
                    && (ring.ActualWidth > 0) == (settings.ProgressMode == CountdownProgressMode.Ring),
                    $"{label} bar {bar.ActualWidth}x{bar.ActualHeight}, ring {ring.ActualWidth}x{ring.ActualHeight}");
                if (settings.ProgressMode == CountdownProgressMode.Ring)
                {
                    Check(ring.ActualWidth == ring.ActualHeight && ring.ActualHeight == component.ActualHeight,
                        $"{label} ring fills height {component.ActualHeight}");
                }
                else if (settings.ProgressMode == CountdownProgressMode.Bar)
                {
                    var shot = await CapturePixelsAsync(bar);
                    Check(CountAlphaPixels(shot.Pixels) > shot.Width, $"{label} track and indicator are painted");
                }
            }

            await CheckCountdownBarLayoutAsync(cases, presenters[0], presenters[3]);

            var target = (CountdownComponent)presenters[4].Content;
            var modelSettings = target.Settings;
            var text = presenters[4].Settings!.Features.Single(f => f.Id == TextFeature.Id).GetSettings<TextFeatureSettings>();
            var inheritedText = (TextBlock)target.TextElement;
            var prefix = (TextBlock)target.FindName("Prefix");
            var connector = (TextBlock)target.FindName("ConnectorText");
            var name = (TextBlock)target.FindName("EventText");
            var number = (TextBlock)target.FindName("ValueText");
            var circle = (Viewbox)target.FindName("Ring");
            text.FontSize = 22;
            text.CharacterSpacing = 160;
            text.FontStyle = Windows.UI.Text.FontStyle.Italic;
            text.LineHeight = 35;
            text.TextAlignment = TextAlignment.Right;
            text.Underline = true;
            modelSettings.EventNameFontSize = 19;
            modelSettings.CountdownFontSize = 43;
            await WaitClockLayoutAsync(root, 120);
            Check(prefix.FontSize == 22 && name.FontSize == 19 && number.FontSize == 43 && name.CharacterSpacing == 0
                && number.CharacterSpacing == 0 && number.TextDecorations == Windows.UI.Text.TextDecorations.None
                && number.LineHeight == 0 && name.FontStyle == Windows.UI.Text.FontStyle.Normal,
                $"independent sizes {prefix.FontSize}, {name.FontSize}, {number.FontSize}, spacing {name.CharacterSpacing}/{number.CharacterSpacing}, decor {number.TextDecorations}, line {number.LineHeight}, style {name.FontStyle}");
            Check(circle.ActualWidth == target.ActualHeight, "ring follows new text height");
            var nameControl = (CountdownTextStyleSettingsControl)editor.FindName("EventNameTextStyleControl");
            var valueControl = (CountdownTextStyleSettingsControl)editor.FindName("CountdownTextStyleControl");
            var connectorsControl = (CountdownTextStyleSettingsControl)editor.FindName("ConnectorsTextStyleControl");
            var nameCustomize = (CheckBox)nameControl.FindName("CustomizeCheckBox");
            var valueCustomize = (CheckBox)valueControl.FindName("CustomizeCheckBox");
            var connectorsCustomize = (CheckBox)connectorsControl.FindName("CustomizeCheckBox");
            var nameBold = (Windows.UI.Xaml.Controls.Primitives.ToggleButton)nameControl.FindName("BoldButton");
            var valueBold = (Windows.UI.Xaml.Controls.Primitives.ToggleButton)valueControl.FindName("BoldButton");
            var nameEmphasize = (Windows.UI.Xaml.Controls.Primitives.ToggleButton)nameControl.FindName("EmphasizeButton");
            var valueEmphasize = (Windows.UI.Xaml.Controls.Primitives.ToggleButton)valueControl.FindName("EmphasizeButton");
            var connectorsEmphasize = (Windows.UI.Xaml.Controls.Primitives.ToggleButton)connectorsControl.FindName("EmphasizeButton");
            var eventSize = (OhMyLockScreen.Shared.Controls.Editing.DraggableNumberBox)nameControl.FindName("FontSizeBox");
            var valueSize = (OhMyLockScreen.Shared.Controls.Editing.DraggableNumberBox)valueControl.FindName("FontSizeBox");
            var configuredSize = modelSettings.EffectiveCountdownFontSize;
            modelSettings.SetTemporaryValue(CountdownComponentSettings.CountdownFontSizeProperty, 60d);
            await WaitClockLayoutAsync(root, 100);
            Check(valueSize.Value == configuredSize && number.FontSize == 60,
                "Countdown's derived editor size ignores temporary font size");
            valueSize.Value = double.NaN;
            Check(modelSettings.BaseValues.EffectiveCountdownFontSize == configuredSize, "Empty size input preserves the base size");
            valueSize.Value = configuredSize;
            modelSettings.ClearTemporaryValue(CountdownComponentSettings.CountdownFontSizeProperty);
            await WaitClockLayoutAsync(root, 100);
            Check(nameCustomize.IsChecked == true && valueCustomize.IsChecked == true && connectorsCustomize.IsChecked == false
                && nameBold.IsChecked == true && valueBold.IsChecked == true
                && name.FontWeight.Weight == 700 && number.FontWeight.Weight == 700, "event and countdown default to customized bold");
            bool FollowsParentTextStyle(TextBlock part) =>
                part.FontWeight.Weight == inheritedText.FontWeight.Weight && part.FontSize == inheritedText.FontSize
                && part.CharacterSpacing == inheritedText.CharacterSpacing && part.FontStyle == inheritedText.FontStyle
                && part.LineHeight == inheritedText.LineHeight && part.LineStackingStrategy == inheritedText.LineStackingStrategy
                && part.TextAlignment == inheritedText.TextAlignment && part.TextDecorations == inheritedText.TextDecorations;

            presenters[4].FontWeight = Windows.UI.Text.FontWeights.Light;
            nameEmphasize.IsChecked = true;
            valueEmphasize.IsChecked = true;
            nameCustomize.IsChecked = false;
            await WaitClockLayoutAsync(root, 100);
            Check(!modelSettings.CustomizeEventNameText && FollowsParentTextStyle(name) && !eventSize.IsEnabled && !nameBold.IsEnabled
                && nameEmphasize.IsEnabled && name.Foreground == target.ThemeAccent
                && valueSize.IsEnabled && number.FontWeight.Weight == 700 && number.FontSize == 43 && number.Foreground == target.ThemeAccent,
                $"event inherits text style while keeping accent ({name.FontSize}, {number.FontSize})");
            valueCustomize.IsChecked = false;
            await WaitClockLayoutAsync(root, 100);
            Check(!modelSettings.CustomizeCountdownText && FollowsParentTextStyle(name) && FollowsParentTextStyle(number)
                && !valueSize.IsEnabled && !valueBold.IsEnabled && valueEmphasize.IsEnabled
                && number.Foreground == target.ThemeAccent,
                "both parts inherit external text style while keeping independent accent");
            presenters[4].FontWeight = Windows.UI.Text.FontWeights.SemiBold;
            text.FontSize = 25;
            text.CharacterSpacing = 80;
            text.LineHeight = 40;
            text.Strikethrough = true;
            modelSettings.Compact = true;
            await WaitClockLayoutAsync(root, 100);
            Check(FollowsParentTextStyle(name) && FollowsParentTextStyle(number) && connectorsControl.Visibility == Visibility.Collapsed
                && number.FontSize == 25 && number.LineHeight == 40, "compact hides connectors control and follows parent");
            connectorsEmphasize.IsChecked = true;
            modelSettings.Compact = false;
            modelSettings.Multiline = false;
            await WaitClockLayoutAsync(root, 100);
            Check(connectorsControl.Visibility == Visibility.Visible && prefix.Foreground == target.ThemeAccent && connector.Foreground == target.ThemeAccent
                && name.FontSize == 25 && number.FontSize == 25,
                "connector emphasis applies independently");
            connectorsEmphasize.IsChecked = false;
            modelSettings.Multiline = true;
            nameCustomize.IsChecked = true;
            await WaitClockLayoutAsync(root, 100);
            Check(name.FontWeight.Weight == 700 && name.FontSize == 19 && name.LineHeight == 0
                && name.Foreground == target.ThemeAccent && FollowsParentTextStyle(number), "only countdown inherits the parent");
            valueCustomize.IsChecked = true;
            nameEmphasize.IsChecked = false;
            valueEmphasize.IsChecked = false;
            modelSettings.Compact = false;
            text.FontStyle = Windows.UI.Text.FontStyle.Normal;
            text.LineHeight = 0;
            text.TextAlignment = TextAlignment.Left;
            text.Strikethrough = false;
            presenters[4].ClearValue(ContentPresenter.FontWeightProperty);
            await WaitClockLayoutAsync(root, 100);
            Check(name.FontWeight.Weight == 700 && number.FontWeight.Weight == 700 && eventSize.IsEnabled && valueSize.IsEnabled
                && name.FontSize == 19 && number.FontSize == 43, "independent bold sizes restored");
            modelSettings.Compact = true;
            modelSettings.Multiline = false;
            target.Height = 96;
            await WaitClockLayoutAsync(root, 120);
            Check(prefix.Visibility == Visibility.Collapsed && circle.ActualWidth == 96 && number.FontSize == 43,
                $"compact ring width {circle.ActualWidth}, size override {number.FontSize}");
            target.Height = double.NaN;
            modelSettings.Multiline = true;
            modelSettings.Compact = false;
            modelSettings.EmphasizeEventName = true;
            modelSettings.EmphasizeCountdown = true;
            modelSettings.AccentBrush = new LinearGradientBrush
            {
                GradientStops =
                {
                    new GradientStop { Color = Colors.Cyan },
                    new GradientStop { Color = Colors.Orange, Offset = 1 }
                }
            };
            await WaitClockLayoutAsync(root, 180);
            Check(name.Foreground is LinearGradientBrush && number.Foreground is LinearGradientBrush
                && prefix.Foreground is not LinearGradientBrush, "gradient applies only to emphasized text");
            await CaptureAsync(cases, "countdown-gradient.png");
            modelSettings.EmphasizeEventName = false;
            modelSettings.EmphasizeCountdown = false;
            modelSettings.EmphasizeConnectors = false;
            await WaitClockLayoutAsync(root, 100);
            Check(name.Foreground is not LinearGradientBrush && prefix.Foreground is not LinearGradientBrush
                && modelSettings.AccentBrush != null, "disabling emphasis restores inherited foreground");
            var source = Descendants(editor).OfType<ComboBox>().Single(c => Windows.UI.Xaml.Automation.AutomationProperties.GetName(c) == "倒计时来源");
            var endPicker = Descendants(editor).OfType<TimePicker>().ElementAt(1);
            modelSettings.SetTemporaryValue(CountdownComponentSettings.EndTimeProperty, now.Date.AddDays(30));
            endPicker.Time = new TimeSpan(13, 45, 0);
            Check(modelSettings.EndTime == now.Date.AddDays(30), "Time picker keeps the temporary date active");
            modelSettings.ClearTemporaryValue(CountdownComponentSettings.EndTimeProperty);
            Check(modelSettings.EndTime == now.Date.AddDays(14).AddHours(13).AddMinutes(45), "time picker preserves target date");
            source.SelectedIndex = 1;
            await WaitClockLayoutAsync(root, 100);
            Check(modelSettings.Source == CountdownSource.Cycle, "source selector updates settings");
            await CaptureAsync(editorHost, "countdown-cycle.png");

            modelSettings.Source = CountdownSource.Fixed;
            modelSettings.EndTime = now.DateTime.AddDays(14);
            modelSettings.EmphasizeEventName = true;
            modelSettings.EmphasizeCountdown = true;
            var barSettings = ((CountdownComponent)presenters[3].Content).Settings;
            foreach (var kind in new[] { BrushEditorKind.Solid, BrushEditorKind.Linear, BrushEditorKind.Radial,
                                         BrushEditorKind.Acrylic, BrushEditorKind.Image })
            {
                var brush = BrushEditorOperations.Create(kind)!;
                if (brush is ImageBrush image)
                {
                    image.ImageSource = new Windows.UI.Xaml.Media.Imaging.BitmapImage(
                        new Uri("ms-appx:///OhMyLockScreen.Shared/Assets/Media/PreviewCover.png"));
                }
                modelSettings.AccentBrush = brush;
                barSettings.AccentBrush = brush;
                await WaitClockLayoutAsync(root, 250);
                await CaptureAsync(cases, $"countdown-{kind}.png");
                var ringShot = await CapturePixelsAsync(circle);
                Check(CountAlphaPixels(ringShot.Pixels) > 0 && BrushEditorOperations.Kind(name.Foreground) == kind
                    && await CountPaintedPixelsAsync(name) > 0, $"{kind} ring and text brush");
            }

            modelSettings.AccentBrush = new LinearGradientBrush
            {
                GradientStops = { new GradientStop { Color = Colors.Red }, new GradientStop { Color = Colors.Red, Offset = 1 } }
            };
            foreach (var percent in new[] { 0, 50, 100 })
            {
                var offset = TimeSpan.FromDays(14 * (percent - 50) / 50);
                modelSettings.StartTime = now.DateTime.AddDays(-14) - offset;
                modelSettings.EndTime = now.DateTime.AddDays(14) - offset;
                await WaitClockLayoutAsync(root, 100);
                var pixels = (await CapturePixelsAsync(circle)).Pixels;
                var red = 0;
                for (var i = 0; i < pixels.Length; i += 4)
                {
                    if (pixels[i + 2] > 128 && pixels[i + 1] < 20)
                    {
                        red++;
                    }
                }
                Check(target.Progress == percent && (percent == 0 ? red == 0 : red > 0), $"ring {percent}% paints {red} red pixels");
            }

            modelSettings.AccentBrush = null;
            modelSettings.CountdownFontSize = null;
            await WaitClockLayoutAsync(root, 100);
            Check(number.FontSize == 32 && valueSize.Value == 32, "reset restores layout size in editor and component");
            Check(target.ThemeAccent != null && name.Foreground == target.ThemeAccent, "clearing custom brush restores theme accent");
            root.RequestedTheme = ElementTheme.Light;
            await WaitClockLayoutAsync(root, 150);
            Check(name.Foreground == target.ThemeAccent && number.Foreground == name.Foreground, "accent follows theme changes");

            var inherited = new SolidColorBrush(Colors.Orange);
            modelSettings.EmphasizeEventName = false;
            modelSettings.EmphasizeCountdown = false;
            modelSettings.EmphasizeConnectors = false;
            presenters[4].Foreground = inherited;
            var initialWidth = target.ActualWidth;
            modelSettings.EventName = "下一次期末考试和假期";
            await WaitClockLayoutAsync(root, 150);
            Check(name.Foreground == inherited && prefix.Foreground == inherited && number.Foreground == inherited
                && connector.Foreground == inherited, $"external foreground reaches all text (component={target.Foreground == inherited}, name={name.Foreground == inherited})");
            Check(target.ActualWidth > initialWidth && circle.ActualWidth == target.ActualHeight && !name.IsTextTrimmed,
                "a longer event expands the component and preserves the ring aspect ratio");
        }
        catch (Exception exception)
        {
            _report.Add("FAIL: " + exception);
        }

        var file = await ApplicationData.Current.LocalFolder.CreateFileAsync("countdown-report.txt", CreationCollisionOption.ReplaceExisting);
        await FileIO.WriteTextAsync(file, string.Join(Environment.NewLine, _report));
        Application.Current.Exit();
    }

    private async Task CheckCountdownBarLayoutAsync(Grid cases, params ComponentPresenter[] presenters)
    {
        foreach (var width in new[] { 500d, 260d, 400d, double.NaN })
        {
            var stretch = width == 400;
            cases.ColumnDefinitions[0].Width = stretch ? new GridLength(width) : GridLength.Auto;
            foreach (var presenter in presenters)
            {
                presenter.HorizontalAlignment = stretch ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
                presenter.Width = stretch ? double.NaN : width;
            }

            await WaitClockLayoutAsync(cases, 150);
            foreach (var presenter in presenters)
            {
                var component = (CountdownComponent)presenter.Content;
                var text = (StackPanel)component.FindName("TextParts");
                var bar = (Muxc.ProgressBar)component.FindName("Bar");
                var multiline = component.Settings.Multiline;
                var expected = double.IsNaN(width)
                    ? (multiline ? text.ActualWidth : 220)
                    : (multiline ? width : width - text.ActualWidth - 8);
                var origin = bar.TransformToVisual(component).TransformPoint(default);
                Check(Math.Abs(bar.ActualWidth - expected) < 1 && Math.Abs(origin.X + bar.ActualWidth - component.ActualWidth) < 1,
                    $"multiline={multiline} width={width} text={text.ActualWidth} bar={origin.X}+{bar.ActualWidth}, expected {expected}");
            }

            if (width == 500)
            {
                await CaptureAsync(cases, "countdown-wide.png");
            }
        }
    }

    private async Task CheckCountdownAcrylicAsync(CountdownComponent component, string stage)
    {
        foreach (var part in new[] { "Prefix", "EventText", "ConnectorText", "ValueText" })
        {
            var block = (TextBlock)component.FindName(part);
            if (block.Visibility == Visibility.Collapsed ||
                (component.Settings.EmphasizeEventName && part == "EventText") ||
                (component.Settings.EmphasizeCountdown && part == "ValueText") ||
                (component.Settings.EmphasizeConnectors && part is "Prefix" or "ConnectorText"))
            {
                continue;
            }

            var pixels = await CountPaintedPixelsAsync(block);
            Check(block.Foreground is AcrylicBrush && pixels > 0, $"{stage} {part}: {pixels} painted pixels");
        }
    }
}
