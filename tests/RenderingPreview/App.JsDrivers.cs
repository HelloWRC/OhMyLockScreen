using System.Reflection;
using System.Text.Json;
using CommunityToolkit.WinUI;
using CommunityToolkit.WinUI.Controls;
using FluentIcons.Common;
using Microsoft.Web.WebView2.Core;
using OhMyLockScreen.Controls.Components;
using OhMyLockScreen.Controls.Editor;
using OhMyLockScreen.Core;
using OhMyLockScreen.Models;
using OhMyLockScreen.Models.Editor;
using OhMyLockScreen.Models.Features.Appearance;
using OhMyLockScreen.Models.Features.Layout;
using OhMyLockScreen.Models.Scene;
using OhMyLockScreen.Services;
using OhMyLockScreen.Services.Features.Appearance;
using OhMyLockScreen.Shared.Controls.Editing;
using OhMyLockScreen.Shared.Controls.Scene;
using OhMyLockScreen.Shared.Controls.UI;
using OhMyLockScreen.Shared.Models.FeatureHost;
using OhMyLockScreen.Shared.Models.Scene;
using OhMyLockScreen.Shared.Models.Scripting;
using OhMyLockScreen.ViewModels;
using OhMyLockScreen.Views.Editor;
using OhMyLockScreen.Views.SettingsPages;
using Windows.Storage;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Automation.Peers;
using Windows.UI.Xaml.Automation.Provider;
using Windows.UI.Xaml.Controls;
using WebView2 = Microsoft.UI.Xaml.Controls.WebView2;

namespace RenderingPreview;

public sealed partial class App
{
    private static async Task VerifyDriverFrameRateSettingsAsync()
    {
        var window = Window.Current;
        var previous = window.Content;
        var settings = IAppHost.GetRequiredService<SettingsService>().Settings;
        var pluggedIn = settings.JsDriverFrameRatePluggedIn;
        var battery = settings.JsDriverFrameRateOnBattery;
        try
        {
            var frame = LoadTemplate<Frame>("DriverSettings");
            window.Content = frame;
            Require(frame.Navigate(typeof(GeneralSettingsPage)), "open general settings");
            var page = (GeneralSettingsPage)frame.Content;
            await WaitUntilAsync(() => page.IsLoaded, "general settings loaded");
            var group = page.FindDescendants().OfType<SettingsExpander>().Single(item => item.Header as string == "驱动器动画帧率");
            group.IsExpanded = true;
            group.StartBringIntoView();
            var choices = group.Items.Cast<SettingsCard>().Select(card => (ComboBox)card.Content).ToArray();
            await WaitUntilAsync(() => choices.All(box => box.IsLoaded && box.ActualWidth > 0), "frame rate choices visible");
            Require(choices is [{ SelectedIndex: 0 }, { SelectedIndex: 2 }] && choices.All(box => box.Items.Count == 3),
                "default frame rates and three choices per power source");
            await CapturePanelAsync(frame, "driver-frame-rate.png");
            var repeaters = page.FindDescendants().OfType<Microsoft.UI.Xaml.Controls.ItemsRepeater>().ToArray();
            Require(repeaters.Length > 0 && repeaters.All(SecondaryViewShutdown.GetTrack), "track settings template repeaters");
            choices[0].SelectedIndex = 1;
            Require(settings.JsDriverFrameRatePluggedIn == JsDriverFrameRate.Fps60 &&
                settings.JsDriverFrameRateOnBattery == JsDriverFrameRate.Fps30, "plugged-in rate is independent");
            choices[1].SelectedIndex = 0;
            Require(settings.JsDriverFrameRatePluggedIn == JsDriverFrameRate.Fps60 &&
                settings.JsDriverFrameRateOnBattery == JsDriverFrameRate.FollowRefreshRate, "battery rate is independent");
            window.Content = previous;
            await WaitUntilAsync(() => !page.IsLoaded, "settings unloaded");
            settings.JsDriverFrameRatePluggedIn = JsDriverFrameRate.Fps30;
            Require(choices[0].SelectedIndex == 1, "unloaded bindings stopped observing settings");
            window.Content = frame;
            await WaitUntilAsync(() => page.IsLoaded && choices[0].SelectedIndex == 2, "settings bindings restored on reload");
            Log("Driver frame rate controls: independent selections and correct defaults");
        }
        finally
        {
            settings.JsDriverFrameRatePluggedIn = pluggedIn;
            settings.JsDriverFrameRateOnBattery = battery;
            window.Content = previous;
        }
    }

    private static async Task VerifyDriverFramesAsync(ScenePresenter scene)
    {
        var settings = IAppHost.GetRequiredService<SettingsService>().Settings;
        var pluggedIn = settings.JsDriverFrameRatePluggedIn;
        var battery = settings.JsDriverFrameRateOnBattery;
        var text = new TextComponentSettings { Text = "0" };
        var opacity = new OpacityFeatureSettings();
        text.SetJsDriver(TextComponentSettings.TextProperty, new JsDriverDefinition
        {
            Script = """
                const now = useFrameTime();
                const elapsed = useSceneTime();
                const angle = useLinear(90);
                const value = useValue();
                let count = 0;
                return () => JSON.stringify([++count, now(), elapsed(), angle(), Number(value())]);
                """
        });
        opacity.SetJsDriver(OpacityFeatureSettings.OpacityProperty, new JsDriverDefinition
        {
            Script = "return useSin(2000, { min: 0.2, max: 1, phase: 0.25 });"
        });
        var component = new ComponentSettings
        {
            Id = TextComponent.Id,
            Settings = text,
            Features = [new FeatureInfo { Id = OpacityFeature.Id, Settings = opacity }]
        };
        var layer = new LayerSettings { Children = [component] };
        var layers = scene.Scene!.Layers;
        try
        {
            settings.JsDriverFrameRatePluggedIn = settings.JsDriverFrameRateOnBattery = JsDriverFrameRate.Fps30;
            layers.Add(layer);
            ComponentPresenter? FindPresenter() => scene.FindDescendants().OfType<ComponentPresenter>()
                .FirstOrDefault(item => ReferenceEquals(item.Settings, component));
            await WaitUntilAsync(() => FindPresenter()?.Content is TextComponent { IsLoaded: true }, "animated text loaded");
            var presenter = FindPresenter()!;
            var label = (TextBlock)((TextComponent)presenter.Content).TextElement;
            var decorator = presenter.Decorators.Elements.OfType<OpacityDecorator>().Single();
            var initial = text.Text;
            text.Text = "1";
            text.Text = "2";
            text.Text = "3";
            Require(text.Text == initial, "base edits queue until the next animation frame");
            await WaitUntilAsync(() => label.Text != initial && label.Text.StartsWith('['), "rendered frame after base edits");
            await MeasureAsync(30);
            settings.JsDriverFrameRatePluggedIn = settings.JsDriverFrameRateOnBattery = JsDriverFrameRate.Fps60;
            await MeasureAsync(60);
            scene.Visibility = Visibility.Collapsed;
            var hidden = Read();
            await Task.Delay(200);
            Require(Read().Count == hidden.Count, "hidden scene stopped submitting frames");
            scene.Visibility = Visibility.Visible;
            await WaitUntilAsync(() => Read().Count > hidden.Count, "resumed animation");
            Require(Read().Milliseconds - hidden.Milliseconds >= 180, "hidden time contributed to the animation");
            Log("Hidden driver paused submissions and resumed at the current scene time");

            (double Count, double Unix, double Milliseconds, double Angle) Read()
            {
                var data = JsonSerializer.Deserialize<double[]>(label.Text)!;
                Require(data[4] == 3 && label.Text == text.Text, "rendered text used the latest base value");
                Require(Math.Abs(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - data[1]) < 2000 && data[2] >= 0,
                    "frame time is a current Unix timestamp and scene time is nonnegative");
                var expected = 0.6 + 0.4 * Math.Cos(Math.Tau * data[2] / 2000);
                Require(decorator.OpacitySpec is { } spec && Math.Abs(spec.Opacity - expected) < 0.002,
                    "rendered opacity and text share one scene clock");
                return (data[0], data[1], data[2], data[3]);
            }

            async Task MeasureAsync(int limit)
            {
                var start = Read();
                await Task.Delay(500);
                var end = Read();
                var frames = end.Count - start.Count;
                var ms = end.Milliseconds - start.Milliseconds;
                Log($"Driver frames at {limit} fps: {frames} updates in {ms:F1} ms");
                Require(frames >= 2 && frames <= Math.Ceiling(ms * limit / 1000) + 1, "live driver frame limit");
                Require(Math.Abs(end.Unix - start.Unix - ms) < 50 && Math.Abs(end.Angle - start.Angle - 0.09 * ms) < 0.1,
                    "animation speed is independent of frame rate");
            }
        }
        finally
        {
            layers.Remove(layer);
            settings.JsDriverFrameRatePluggedIn = pluggedIn;
            settings.JsDriverFrameRateOnBattery = battery;
        }
    }

    private static async Task VerifyDriverCompletionsAsync(WebView2 browser, EditorDockPane pane)
    {
        await browser.ExecuteScriptAsync("""
            (() => {
                const editor = monaco.editor.getEditors()[0];
                const prefix = editor.getModel().getLineContent(1).indexOf("useValue");
                editor.setPosition({ lineNumber: 1, column: prefix + 4 });
                editor.trigger("preview", "editor.action.triggerSuggest", {});
            })();
            """);
        try
        {
            // Monaco 的候选列表会虚拟化。统计真正落在列表和 WebView 内的完整行。
            const string measure = """
                (() => {
                    const list = document.querySelector(".suggest-widget.visible .monaco-list");
                    if (!list) return null;
                    const bounds = list.getBoundingClientRect();
                    const rows = [...list.querySelectorAll(".monaco-list-row")];
                    if (!rows.length) return null;
                    const visible = rows.filter(row => {
                        const rect = row.getBoundingClientRect();
                        return rect.height > 0 && rect.top >= Math.max(0, bounds.top) - 0.5
                            && rect.bottom <= Math.min(innerHeight, bounds.bottom) + 0.5;
                    });
                    return [innerHeight, Number(rows[0].getAttribute("aria-setsize")), visible.length];
                })();
                """;
            int[]? result = null;
            for (var i = 0; i < 40; i++)
            {
                await Task.Delay(75);
                result = JsonSerializer.Deserialize<int[]>(await browser.ExecuteScriptAsync(measure));
                if (result is [_, >= 4, >= 4])
                {
                    break;
                }
            }

            Require(result is [_, >= 4, _], "Monaco must offer multiple use hooks");
            await CapturePanelAsync(pane, "driver-completion.png");
            Log($"Monaco completion menu: {result![2]} fully visible of {result[1]} items at {result[0]} px");
            Require(result[2] >= 4, "completion menu collapsed at the default dock height");
        }
        finally
        {
            await browser.ExecuteScriptAsync("monaco.editor.getEditors()[0].trigger('preview', 'hideSuggestWidget', {});");
        }
    }

    private static async Task VerifyDriverErrorsAsync(EditorDockHost dock, SceneEditorViewModel model,
        LayerSettings layer, ComponentSettings component, OpacityFeatureSettings opacity, WebView2 browser,
        Func<bool> isLayoutAnimating)
    {
        var pane = (EditorDockPane)dock.FindName("BottomRight");
        var driver = (EditorDockPane)dock.FindName("BottomLeft");
        var entry = dock.FindDescendants().OfType<Button>().Single(button =>
            button.DataContext is EditorDockButton data && data.Item.Id == ErrorListPanel.PanelId);
        var property = OpacityFeatureSettings.OpacityProperty;
        var original = opacity.GetJsDriver(property);
        var grid = new GridElement();
        layer.Rows.Add(grid);
        try
        {
            model.Select(layer);
            dock.Toggle(driver.Item!);
            await WaitUntilAsync(() => !isLayoutAnimating() && driver.Item == null, "close driver before navigation");
            var script = string.Concat(Enumerable.Repeat("// test\r\n", 30)) + "return () => {\r\n  return missing;\r\n}";
            opacity.SetJsDriver(property, new JsDriverDefinition { Script = script });
            grid.SetJsDriver(GridElement.ValueProperty, new JsDriverDefinition { Script = "const x = ;" });
            ((IInvokeProvider)new ButtonAutomationPeer(entry).GetPattern(PatternInterface.Invoke)).Invoke();
            await WaitUntilAsync(() => !isLayoutAnimating() && pane.Item?.Id == ErrorListPanel.PanelId, "open error list");
            var panel = pane.FindDescendants().OfType<ErrorListPanel>().Single();
            var errors = (ListView)panel.FindName("Errors");
            await WaitUntilAsync(() => errors.Items.Count == 2 && errors.ContainerFromIndex(1) != null, "two live errors");
            var row = errors.Items.Cast<DriverErrorRow>().Single(item => item.Kind == "运行时");
            Require(row.ObjectName == "晚间问候" && row.Label == "不透明度" && row.Line == "32" && row.Column == "10",
                "unselected runtime error and CRLF location");
            model.SelectedItem!.IsExpanded = false;
            await CapturePanelAsync((Grid)dock.FindName("BottomArea"), "driver-errors.png");
            Require(!model.SelectedItem.IsExpanded, "parent collapsed before navigation");
            var peer = FrameworkElementAutomationPeer.CreatePeerForElement(errors);
            var item = peer.GetChildren()[errors.Items.IndexOf(row)];
            ((IInvokeProvider)item.GetPattern(PatternInterface.Invoke)).Invoke();
            await WaitUntilAsync(() => !isLayoutAnimating() && model.SelectedModel == component &&
                driver.Item?.Id == JsDriverPanel.PanelId && browser.Visibility == Visibility.Visible, "navigate to feature");
            Require(model.SelectedItem?.Parent?.IsExpanded == true, "reveal selected component in collapsed tree");
            await CapturePanelAsync(pane, "driver-errors-split.png");
            var location = await browser.ExecuteScriptAsync("""
                (() => {
                    const editor = monaco.editor.getEditors()[0];
                    const { lineNumber, column } = editor.getPosition();
                    const visible = editor.getVisibleRanges().some(r => r.startLineNumber <= lineNumber && r.endLineNumber >= lineNumber);
                    return [lineNumber, column, visible, editor.getModel().getLineContent(lineNumber)];
                })()
                """);
            Require(location == """[32,10,true,"  return missing;"]""", "Monaco error navigation: " + location);
            var width = panel.Width;
            panel.Width = EditorDockLayout.MinimumWidth;
            await WaitUntilAsync(() => ((Grid)panel.FindName("Headings")).Visibility == Visibility.Collapsed,
                "compact error list");
            await CapturePanelAsync((Grid)dock.FindName("BottomArea"), "driver-errors-narrow.png");
            panel.Width = width;
            grid.SetJsDriver(GridElement.ValueProperty, null);
            await browser.ExecuteScriptAsync("monaco.editor.getEditors()[0].getModel().setValue('return () => 0.5;')");
            await WaitUntilAsync(() => errors.Items.Count == 0 && opacity.Opacity == 0.5, "repair clears errors");
            opacity.SetJsDriver(property, new JsDriverDefinition
            {
                Script = "const read = useValue();\nreturn () => {\n  if (read() < 0.5) throw Error('low');\n  return 0.75;\n};"
            });
            Require(opacity.Opacity == 0.75 && errors.Items.Count == 0, "valid first evaluation");
            opacity.Opacity = 0.25;
            await WaitUntilAsync(() => errors.Items.Count == 1 && errors.Items[0] is DriverErrorRow { Line: "3", Message: "low" },
                "input change creates a runtime error after successful initialization");
            opacity.Opacity = 0.8;
            await WaitUntilAsync(() => errors.Items.Count == 0 && opacity.Opacity == 0.75,
                "successful input change clears the error without editing");
            Log("Error list selected a feature, opened its script, revealed line 32 column 10 and cleared after repair");
        }
        finally
        {
            if (pane.Item != null) dock.Toggle(pane.Item);
            layer.Rows.Remove(grid);
            opacity.SetJsDriver(property, original);
        }
        await WaitUntilAsync(() => !isLayoutAnimating() && pane.Item == null, "close error list");
    }

    private static async Task VerifyDriverRowLayoutAsync(PropertyEditorRow row, JsDriverActions actions)
    {
        var input = (Grid)row.FindName("InputGrid");
        double Left(FrameworkElement element) => element.TransformToVisual(row).TransformPoint(default).X;

        var originalWidth = row.MaxWidth;
        try
        {
            row.MaxWidth = 144;
            await WaitUntilAsync(() => row.ActualWidth <= 145 && Grid.GetRow(input) == 1
                && Math.Abs(input.ActualWidth - row.ActualWidth) < 1, "stacked property input fills its row");
            Require(Math.Abs(Left(input)) < 1 && Math.Abs(Left(actions) + actions.ActualWidth - row.ActualWidth) < 1,
                "Stacked property editor aligns with both edges");
        }
        finally
        {
            row.MaxWidth = originalWidth;
        }

        await WaitUntilAsync(() => Grid.GetRow(input) == 0
            && Math.Abs(Left(actions) - Left(input) - input.ActualWidth - 8) < 1, "inline driver keeps its gutter");
    }

    private static async Task<JsDriverPanel> VerifyJsDriversAsync(EditorDockHost dock, SceneEditorViewModel model,
        LayerSettings layer, Func<bool> isLayoutAnimating)
    {
        var opacity = new OpacityFeatureSettings { Opacity = 0.8 };
        var component = new ComponentSettings
        {
            Id = TextComponent.Id,
            Name = "晚间问候",
            Settings = new TextComponentSettings { Text = "晚安" },
            Features = [new FeatureInfo { Id = OpacityFeature.Id, Settings = opacity }]
        };
        var right = (EditorDockPane)dock.FindName("RightTop");
        var bottom = (EditorDockPane)dock.FindName("BottomLeft");
        var column = (ColumnDefinition)dock.FindName("RightColumn");
        var width = column.Width;
        JsDriverActions? Actions() => right.FindDescendants().OfType<JsDriverActions>()
            .FirstOrDefault(a => ReferenceEquals(a.Source, opacity) && a.PropertyName == "Opacity" && a.IsLoaded);
        static void Click(JsDriverActions button) =>
            ((IToggleProvider)new ToggleButtonAutomationPeer(button).GetPattern(PatternInterface.Toggle)).Toggle();
        static void AltClick(JsDriverActions button) =>
            typeof(JsDriverActions).GetMethod("ActivateDriver", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(button, [true]);
        try
        {
            layer.Children.Add(component);
            model.Select(component);
            await WaitUntilAsync(() => Actions() is { ActualWidth: > 0 }, "driver actions on a custom opacity row");
            var actions = Actions()!;
            actions.StartBringIntoView();
            await Task.Delay(300);
            var opacityRow = right.FindDescendants().OfType<PropertyEditorRow>()
                .Single(item => ReferenceEquals(item.FindName("Driver"), actions));
            await VerifyDriverRowLayoutAsync(opacityRow, actions);
            Require(actions is { IsChecked: false, Content: ViewFluentIcon
                { Icon: Icon.FStop, IconSize: IconSize.Size20, IconVariant: IconVariant.Regular } }
                && !opacity.HasTemporaryValues, "one F Stop toggle, initially off");
            Click(actions);
            await WaitUntilAsync(() => opacity.HasTemporaryValues && actions.IsChecked == true, "passthrough enabled");
            Require(opacity.GetJsDriver(OpacityFeatureSettings.OpacityProperty)?.Script == JsDriverDefinition.DefaultScript,
                "default script");
            // 展开底部面板的最后一帧会写回列宽，等它完成再验证最窄布局。
            await WaitUntilAsync(() => bottom.Item?.Id == JsDriverPanel.PanelId && !isLayoutAnimating(), "driver dock settled");
            await CapturePanelAsync(right, "driver-inspector.png");
            column.Width = new GridLength(EditorDockLayout.MinimumWidth + 2 * EditorDockGeometry.Gutter);
            await WaitUntilAsync(() => Math.Abs(right.ActualWidth - EditorDockLayout.MinimumWidth) < 1,
                "driver row at minimum panel width");
            await CapturePanelAsync(right, "driver-narrow.png");
            column.Width = width;
            await WaitUntilAsync(() => bottom.Item?.Id == JsDriverPanel.PanelId &&
                bottom.FindDescendants().OfType<JsDriverPanel>().Any(), "driver docked at bottom");
            var panel = bottom.FindDescendants().OfType<JsDriverPanel>().Single();
            Require(panel.Header as string == "JS 驱动器/晚间问候/不透明度", $"unexpected driver header: {panel.Header}");
            component.Name = "问候语";
            Require(panel.Header as string == "JS 驱动器/问候语/不透明度", "driver header follows renaming");
            component.SetTemporaryValue(ComponentSettings.NameProperty, "临时名称");
            component.Name = "晚间问候";
            Require(panel.Header as string == "JS 驱动器/晚间问候/不透明度", "header follows base name under an override");
            component.ClearTemporaryValue(ComponentSettings.NameProperty);
            var browser = (WebView2)panel.FindName("Browser");
            Log("Opened bottom driver panel");
            browser.NavigationCompleted += (_, e) => Log($"Editor navigation success={e.IsSuccess} {e.WebErrorStatus}");
            await WaitUntilAsync(() => browser.CoreWebView2 != null && browser.Visibility == Visibility.Visible && browser.Opacity == 1,
                "local Monaco loaded");
            const string editor = "monaco.editor.getEditors()[0].getModel()";
            await Task.Delay(350);
            Require(JsonSerializer.Deserialize<string>(await browser.ExecuteScriptAsync(editor + ".getValue()")) == JsDriverDefinition.DefaultScript,
                "editor displays the default script");
            async Task VerifyTypeAsync(string type)
            {
                await browser.ExecuteScriptAsync("""
                    window.typeHint = null;
                    (async () => {
                        const model = monaco.editor.getEditors()[0].getModel();
                        const worker = await monaco.languages.typescript.getJavaScriptWorker();
                        const language = await worker(model.uri);
                        const file = model.uri.toString();
                        const position = model.getValue().indexOf("useValue") + 3;
                        const completions = await language.getCompletionsAtPosition(file, position, {});
                        const names = new Set(completions.entries.map(entry => entry.name));
                        for (const name of ["useFrameTime", "useSceneTime", "useLinear", "useSin", "useCos",
                                            "useTriangle", "useSawtooth", "useSquare"]) {
                            if (!names.has(name)) throw new Error("Missing completion: " + name);
                        }
                        const info = await language.getQuickInfoAtPosition(file, position);
                        window.typeHint = info?.displayParts.map(p => p.text).join("") || "missing";
                    })().catch(e => window.typeHint = String(e));
                    """);
                var hint = "null";
                for (var i = 0; i < 60 && hint == "null"; i++)
                {
                    await Task.Delay(100);
                    hint = await browser.ExecuteScriptAsync("window.typeHint");
                }
                Log("Monaco type hint " + hint);
                Require(hint.Contains("useValue") && hint.Contains(type), "actual TypeScript language service");
            }
            await VerifyTypeAsync("number");
            var file = await ApplicationData.Current.LocalFolder.CreateFileAsync("driver-monaco.png", CreationCollisionOption.ReplaceExisting);
            using (var stream = await file.OpenAsync(FileAccessMode.ReadWrite))
            {
                await browser.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream);
            }

            await CapturePanelAsync(bottom, "driver-panel.png");
            await VerifyDriverCompletionsAsync(browser, bottom);
            await browser.ExecuteScriptAsync(editor + ".setValue('const v = useValue();\\nreturn () => v() / 2;')");
            await WaitUntilAsync(() => opacity.Opacity == 0.4, "script edits update the live model");
            Require(opacity.BaseValues.Opacity == 0.8, "editor left base value intact");
            var active = opacity.GetJsDriver(OpacityFeatureSettings.OpacityProperty);
            dock.Toggle(bottom.Item!);
            await WaitUntilAsync(() => !panel.IsLoaded, "hide script editor");
            Click(actions);
            await WaitUntilAsync(() => panel.IsLoaded && actions.IsChecked == true, "reopen an enabled driver");
            Require(ReferenceEquals(active, opacity.GetJsDriver(OpacityFeatureSettings.OpacityProperty))
                && opacity.Opacity == 0.4, "reopening must not restart the driver");
            AltClick(actions);
            Require(actions.IsChecked == false && opacity.Opacity == 0.8 &&
                !((ToggleSwitch)panel.FindName("EnabledSwitch")).IsOn, "Alt disables without losing the base");
            Click(actions);
            Require(actions.IsChecked == true && opacity.Opacity == 0.4 &&
                opacity.GetJsDriver(OpacityFeatureSettings.OpacityProperty)?.Script == active?.Script,
                "re-enabling retained the existing script");
            await browser.ExecuteScriptAsync(editor + ".setValue('return () => unknownVariable;')");
            await WaitUntilAsync(() => opacity.Opacity == 0.8 && ((TextBlock)panel.FindName("ErrorText")).Text.Length > 0,
                "runtime error in panel and fallback in canvas");
            await CapturePanelAsync(bottom, "driver-error.png");
            ((ToggleSwitch)panel.FindName("EnabledSwitch")).IsOn = false;
            Require(!opacity.HasTemporaryValues && actions.IsChecked == false, "panel can turn a driver off");
            var text = (TextComponentSettings)component.Settings!;
            var textActions = right.FindDescendants().OfType<JsDriverActions>()
                .Single(a => ReferenceEquals(a.Source, text) && a.PropertyName == nameof(text.Text));
            Click(textActions);
            await WaitUntilAsync(() => ((TextBlock)panel.FindName("TypeText")).Text.Contains("string"), "rebind to generated text row");
            await Task.Delay(350);
            await VerifyTypeAsync("string");
            Require(textActions.IsChecked == true && text.HasTemporaryValues &&
                panel.Header as string == "JS 驱动器/晚间问候/文本", "first click enables and opens a generated property");
            component.Name = "";
            Require(panel.Header as string == "JS 驱动器/文本/文本", "unnamed component uses registry display name");
            component.Name = "晚间问候";
            ((ToggleSwitch)panel.FindName("EnabledSwitch")).IsOn = false;
            await browser.ExecuteScriptAsync(editor + ".setValue('const volume = useVolume();\\nreturn () => volme();')");
            await VerifyDriverMarkersAsync(browser, expectTypo: true);
            await browser.ExecuteScriptAsync(editor + ".setValue(\"return () => 'new';\")");
            await VerifyDriverMarkersAsync(browser, expectTypo: false);
            await WaitUntilAsync(() => text.GetJsDriver(TextComponentSettings.TextProperty) is { Enabled: false, Script: "return () => 'new';" },
                "edit a disabled driver");
            Require(text.Text == "晚安", "disabled driver changed text");
            ((ToggleSwitch)panel.FindName("EnabledSwitch")).IsOn = true;
            await WaitUntilAsync(() => text.Text == "new" && textActions.IsChecked == true,
                "panel toggle updates generated row and renderer");
            await browser.ExecuteScriptAsync(editor + ".setValue('const time = useTime();\\nlet n = 0;\\nreturn () => String(time()) + \":\" + ++n;')");
            await WaitUntilAsync(() => text.Text.Contains(':'), "clock driver initialized");
            var firstTick = text.Text;
            await WaitUntilAsync(() => text.Text != firstTick && !text.Text.EndsWith(":1", StringComparison.Ordinal),
                "clock driver invalidated the same closure");
            Require(text.BaseValues.Text == "晚安", "clock ticks preserve the text base");
            Log("Live useTime notification reused the JS closure on the view dispatcher");
            Require(opacity.GetJsDriver(OpacityFeatureSettings.OpacityProperty)?.Script == "return () => unknownVariable;",
                "switching targets preserved the disabled opacity script");
            dock.Toggle(bottom.Item!);
            await WaitUntilAsync(() => !panel.IsLoaded, "hide editor before Alt click");
            AltClick(textActions);
            Require(!text.HasTemporaryValues && textActions.IsChecked == false && !dock.IsOpen(JsDriverPanel.PanelId),
                "Alt click does not reopen the editor");
            Click(textActions);
            await WaitUntilAsync(() => panel.IsLoaded && textActions.IsChecked == true, "reopen preserved text script");
            Log("F Stop toggle, click to enable/open, Alt branch, panel disable, live title and retained script");
            await VerifyDriverErrorsAsync(dock, model, layer, component, opacity, browser, isLayoutAnimating);
            model.Select(layer);
            await WaitUntilAsync(() => browser.Visibility == Visibility.Collapsed, "clear target on selection change");
            var row = new GridElement();
            layer.Rows.Add(row);
            try
            {
                panel.Edit(row, GridElement.ValueProperty, "尺寸");
                Require(browser.Visibility == Visibility.Visible, "editing a grid row");
                layer.Rows.Remove(row);
                Require(browser.Visibility == Visibility.Collapsed, "removing a grid row clears its driver");
            }
            finally
            {
                layer.Rows.Remove(row);
            }

            model.Select(component);
            panel.Edit(opacity, OpacityFeatureSettings.OpacityProperty, "不透明度");
            component.Features.Clear();
            Require(browser.Visibility == Visibility.Collapsed, "removing a feature clears its driver");
            panel.Edit(text, TextComponentSettings.TextProperty, "文本");
            var item = bottom.Item!;
            dock.Toggle(item);
            await WaitUntilAsync(() => !panel.IsLoaded, "hide panel before replacing settings");
            component.Settings = new TextComponentSettings();
            dock.Toggle(item);
            await WaitUntilAsync(() => panel.IsLoaded, "reopen panel after replacing settings");
            Require(browser.Visibility == Visibility.Collapsed && panel.Header as string == "JS 驱动器",
                "a hidden panel must forget replaced settings");

            component.Features.Add(new FeatureInfo { Id = "omls.features.layout.layout", Settings = new LayoutFeatureSettings() });
            component.Features.Add(new FeatureInfo { Id = "omls.features.layout.transform", Settings = new TransformFeatureSettings() });
            bool HasAction(string name) => right.FindDescendants().OfType<JsDriverActions>()
                .Any(button => button.IsLoaded && button.Visibility == Visibility.Visible && button.PropertyName == name);
            await WaitUntilAsync(() => HasAction(nameof(LayoutFeatureSettings.Width)) && HasAction(nameof(TransformFeatureSettings.ScaleX)),
                "layout and transform driver actions");
            Require(!HasAction(nameof(LayoutFeatureSettings.IsAutoAlignment)) && !HasAction(nameof(TransformFeatureSettings.IsScaleLocked)),
                "editor-only alignment and scale options do not offer drivers");
            Log("JS driver toggle, bottom dock, offline Monaco types, live edit, runtime error and cleanup");
            return panel;
        }
        catch (Exception error)
        {
            Log($"Driver panel check failed: {error}");
            var browser = bottom.FindDescendants().OfType<WebView2>().FirstOrDefault();
            if (browser?.CoreWebView2 != null)
            {
                Log(await browser.ExecuteScriptAsync(
                    "[location.href, document.title, typeof monaco, typeof bridge, document.visibilityState, typeof monaco === 'object' && monaco.editor?.getModels().length, performance.getEntriesByType('resource').map(r => [r.name, r.transferSize])]"));
            }

            throw;
        }
        finally
        {
            column.Width = width;
            if (bottom.Item is { Id: JsDriverPanel.PanelId } item)
            {
                dock.Toggle(item);
            }

            model.Select(layer);
            component.Features.Clear();
            layer.Children.Remove(component);
            await Task.Delay(100);
        }
    }

    private static async Task VerifyDriverMarkersAsync(WebView2 browser, bool expectTypo)
    {
        const string readErrors = """
            (() => {
                const model = monaco.editor.getEditors()[0].getModel();
                return monaco.editor.getModelMarkers({ resource: model.uri })
                    .filter(marker => marker.severity === monaco.MarkerSeverity.Error)
                    .map(marker => [marker.code, marker.startLineNumber, marker.startColumn, model.getValueInRange(marker)]);
            })()
            """;
        string errors = "";
        for (var i = 0; i < 50; i++)
        {
            await Task.Delay(100);
            errors = await browser.ExecuteScriptAsync(readErrors);
            // 语言服务可能给出拼写建议 (2552)，也可能只报告名称不存在 (2304)。
            var typoAtSource = errors is """[["2552",2,14,"volme"]]""" or """[["2304",2,14,"volme"]]""";
            if (expectTypo ? typoAtSource : errors == "[]")
            {
                Log($"Monaco closure diagnostics on disabled driver: {errors}");
                return;
            }
        }

        throw new InvalidOperationException($"Unexpected Monaco diagnostics for typo={expectTypo}: {errors}");
    }
}
