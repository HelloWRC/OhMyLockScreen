using System.Reflection;
using System.Text.Json;
using CommunityToolkit.WinUI;
using FluentIcons.Common;
using Microsoft.Web.WebView2.Core;
using OhMyLockScreen.Controls.Components;
using OhMyLockScreen.Controls.Editor;
using OhMyLockScreen.Models.Editor;
using OhMyLockScreen.Models.Features.Appearance;
using OhMyLockScreen.Models.Features.Layout;
using OhMyLockScreen.Models.Scene;
using OhMyLockScreen.Services.Features.Appearance;
using OhMyLockScreen.Shared.Controls.Editing;
using OhMyLockScreen.Shared.Controls.UI;
using OhMyLockScreen.Shared.Models.FeatureHost;
using OhMyLockScreen.Shared.Models.Scene;
using OhMyLockScreen.Shared.Models.Scripting;
using OhMyLockScreen.ViewModels;
using OhMyLockScreen.Views.Editor;
using Windows.Storage;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Automation.Peers;
using Windows.UI.Xaml.Automation.Provider;
using Windows.UI.Xaml.Controls;
using WebView2 = Microsoft.UI.Xaml.Controls.WebView2;

namespace RenderingPreview;

public sealed partial class App
{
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

    private static async Task<JsDriverPanel> VerifyJsDriversAsync(EditorDockHost dock, SceneEditorViewModel model, LayerSettings layer)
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
            Require(actions is { IsChecked: false, Content: ViewFluentIcon
                { Icon: Icon.FStop, IconSize: IconSize.Size20, IconVariant: IconVariant.Regular } }
                && !opacity.HasTemporaryValues, "one F Stop toggle, initially off");
            Click(actions);
            await WaitUntilAsync(() => opacity.HasTemporaryValues && actions.IsChecked == true, "passthrough enabled");
            Require(opacity.GetJsDriver(OpacityFeatureSettings.OpacityProperty)?.Script == JsDriverDefinition.DefaultScript,
                "default script");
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
                        const info = await language.getQuickInfoAtPosition(file, model.getValue().indexOf("useValue") + 3);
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
