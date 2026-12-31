using System.Runtime.InteropServices.WindowsRuntime;
using CommunityToolkit.WinUI;
using OhMyLockScreen.Controls.Components;
using OhMyLockScreen.Controls.Editor;
using OhMyLockScreen.Core;
using OhMyLockScreen.Models.Editor;
using OhMyLockScreen.Models.Features.Appearance;
using OhMyLockScreen.Models.Scene;
using OhMyLockScreen.Services;
using OhMyLockScreen.Services.Features.Appearance;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using OhMyLockScreen.Shared.Controls.Editing;
using OhMyLockScreen.Shared.Models.FeatureHost;
using OhMyLockScreen.Shared.Models.Scene;
using OhMyLockScreen.Shared.Services.Registry;
using OhMyLockScreen.ViewModels;
using OhMyLockScreen.Views.Editor;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Automation.Peers;
using Windows.UI.Xaml.Automation.Provider;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;

namespace RenderingPreview;

public sealed partial class App
{
    private static async Task VerifyManagedPropertiesPanelAsync(EditorDockHost dock, SceneEditorViewModel model, LayerSettings layer)
    {
        const string panelId = "omls.managedProperties";
        var settings = IAppHost.GetRequiredService<SettingsService>().Settings;
        var registry = IAppHost.GetRequiredService<EditorPanelRegistry>();
        var previousLayout = settings.EditorDockLayout.Snapshot();
        var rightColumn = (ColumnDefinition)dock.FindName("RightColumn");
        var originalWidth = rightColumn.Width;
        var pane = (EditorDockPane)dock.FindName("RightBottom");
        Button? Entry() => dock.FindDescendants().OfType<Button>()
            .SingleOrDefault(button => button.DataContext is EditorDockButton data && data.Item.Id == panelId);
        static void Invoke(Button button) =>
            ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();

        var text = new TextComponentSettings { Text = "晚安" };
        var opacity = new OpacityFeatureSettings { Opacity = 0.8 };
        var component = new ComponentSettings
        {
            Id = TextComponent.Id,
            Name = "晚间问候",
            Settings = text,
            Features = [new FeatureInfo { Id = OpacityFeature.Id, Settings = opacity }]
        };
        Require(!settings.IsDebugOptionsEnabled && Entry() == null && !dock.IsOpen(panelId)
            && registry.Find(panelId) == null, "no managed property entry outside debug mode");
        try
        {
            settings.IsDebugOptionsEnabled = true;
            await WaitUntilAsync(() => Entry() is { IsLoaded: true }, "debug panel entry appeared");
            Require(!dock.IsOpen(panelId), "debug panel is initially collapsed");
            model.Select(layer);
            Invoke(Entry()!);
            await WaitUntilAsync(() => dock.IsOpen(panelId) && pane.Item?.Id == panelId
                && pane.FindDescendants().OfType<ManagedPropertiesPanel>().Any(panel => panel.IsLoaded), "open debugging panel on right");
            var panel = pane.FindDescendants().OfType<ManagedPropertiesPanel>().Single();
            Log("Debug-only dock button opened the managed properties panel");
            bool Displays(string name, string baseValue, string effective) =>
                panel.Groups.SelectMany(group => group.Rows).Any(row => row.Name == name
                    && row.BaseValue == baseValue && row.EffectiveValue == effective && row.IsDifferent == (baseValue != effective));
            await WaitUntilAsync(() => Displays(nameof(LayerSettings.Name), layer.Name, layer.Name), "selected layer settings");
            layer.Children.Add(component);
            model.Select(component);
            await WaitUntilAsync(() => Displays(nameof(text.Text), "晚安", "晚安") && Displays(nameof(opacity.Opacity), "0.8", "0.8"),
                "component and feature groups");
            await Task.Delay(300);
            var opacityRow = panel.Groups.SelectMany(group => group.Rows).Single(row => row.Name == nameof(opacity.Opacity));
            Require(opacityRow.OwnerType == nameof(OpacityFeatureSettings) && opacityRow.ValueType == "double"
                && opacityRow.DefaultValue == "1" && opacityRow.Coerce != "无", "registered opacity metadata");
            var opacityButton = panel.FindDescendants().OfType<Button>().Single(item => ReferenceEquals(item.DataContext, opacityRow));
            opacityButton.StartBringIntoView();
            await Task.Delay(280);
            var flyout = (Flyout)opacityButton.Flyout;
            var details = (ContentControl)flyout.Content;
            var scenes = IAppHost.GetRequiredService<ISceneService>();
            var sceneId = model.Scene!.SceneId;
            T Field<T>(string name) where T : FrameworkElement =>
                details.FindDescendants().OfType<T>().Single(element => element.Name == name);
            async Task OpenDetailsAsync()
            {
                Invoke(opacityButton);
                await WaitUntilAsync(() => details.IsLoaded && details.ActualWidth > 0 && details.FindDescendants()
                    .OfType<TextBlock>().Any(label => label.Text == nameof(OpacityFeatureSettings)), "property registration details");
            }
            async Task CloseDetailsAsync()
            {
                flyout.Hide();
                await WaitUntilAsync(() => !details.IsLoaded, "dismiss property details");
            }
            async Task ApplyAsync(string value)
            {
                Field<TextBox>("TemporaryInputBox").Text = value;
                await Task.Yield();
                Invoke(Field<Button>("ApplyTemporaryButton"));
            }

            scenes.FlushPending();
            model.RefreshSaveStatus();
            var savedStatus = model.SaveStatus;
            text.SetTemporaryValue(TextComponentSettings.TextProperty, "早安");
            await OpenDetailsAsync();
            await ApplyAsync("0.3");
            await WaitUntilAsync(() => Displays(nameof(text.Text), "晚安", "早安") && Displays(nameof(opacity.Opacity), "0.8", "0.3"),
                "debug panel applies a temporary override");
            Require(!scenes.HasPendingChanges(sceneId), "applying temporary values leaves the scene clean");
            await ApplyAsync("invalid");
            await WaitUntilAsync(() => Field<TextBlock>("TemporaryErrorText") is { Visibility: Visibility.Visible, Text.Length: > 0 },
                "invalid value displays an error");
            Require(opacity.Opacity == 0.3 && opacity.BaseValues.Opacity == 0.8
                && model.SaveStatus == savedStatus && !scenes.HasPendingChanges(sceneId),
                "invalid input preserves both values and save state");
            await CapturePanelAsync(details, "managed-properties-error.png");
            await CloseDetailsAsync();
            Require(opacity.Opacity == 0.3, "temporary value survives closing the flyout");
            var inspector = dock.FindDescendants().OfType<OpacitySettingsControl>().Single(control => control.Settings == opacity);
            var opacityInput = await FindInputAsync<DraggableNumberBox>(inspector, nameof(opacity.Opacity));
            opacityInput.Value = 0.6;
            await WaitUntilAsync(() => Displays(nameof(opacity.Opacity), "0.6", "0.3"), "base edit hidden by override");
            scenes.FlushPending();

            bool HasVisibleValues()
            {
                var labels = opacityButton.FindDescendants().OfType<TextBlock>()
                    .Where(label => label.Visibility == Visibility.Visible && !label.IsTextTrimmed)
                    .Select(label => label.Text).ToHashSet();
                return labels.Contains("0.6") && labels.Contains("0.3");
            }

            Require(HasVisibleValues(), "debug row shows untruncated base and effective values");
            var area = (Grid)dock.FindName("RightArea");
            await CapturePanelAsync(area, "managed-properties.png");
            rightColumn.Width = new GridLength(EditorDockLayout.MinimumWidth + 2 * EditorDockGeometry.Gutter);
            await WaitUntilAsync(() => Math.Abs(pane.ActualWidth - EditorDockLayout.MinimumWidth) < 1, "narrow debug panel");
            await CapturePanelAsync(area, "managed-properties-narrow.png");
            Require(HasVisibleValues(), "narrow debug row shows both values");
            rightColumn.Width = originalWidth;
            area.UpdateLayout();
            Log("Captured default and narrow managed properties panes");

            await OpenDetailsAsync();
            var clear = Field<Button>("ClearTemporaryButton");
            Require(clear.IsEnabled && Field<TextBox>("TemporaryInputBox").Text == "0.3",
                "the current override can be inspected and cleared after reopening");
            await CapturePanelAsync(details, "managed-properties-details.png");
            Invoke(clear);
            await WaitUntilAsync(() => opacity.Opacity == 0.6 && !opacity.HasTemporaryValues, "clear restores the edited base");
            await ApplyAsync("0.6");
            await WaitUntilAsync(() => opacity.HasTemporaryValues && clear.IsEnabled && !opacityRow.IsDifferent,
                "an equal-value override remains clearable");
            Invoke(clear);
            await WaitUntilAsync(() => !opacity.HasTemporaryValues, "clear an equal-value override");
            Require(opacity.Opacity == 0.6 && !scenes.HasPendingChanges(sceneId), "clearing overrides does not dirty the scene");
            await CloseDetailsAsync();
            Log("Temporary input, errors, reopening, slider edit, equal-value override and clearing");
            var blendButton = panel.FindDescendants().OfType<Button>().Single(button =>
                button.DataContext is ManagedPropertyRow { Name: nameof(OpacityFeatureSettings.BlendMode) });
            Invoke(blendButton);
            await WaitUntilAsync(() => details.IsLoaded && details.Content == blendButton.DataContext,
                "open the blend mode property");
            var choices = Field<ComboBox>("TemporaryChoice");
            await WaitUntilAsync(() => choices.SelectedItem is "Normal", "enum input shows the current value");
            await CapturePanelAsync(details, "managed-properties-enum.png");
            var blendRow = (ManagedPropertyRow)blendButton.DataContext;
            Require(choices.Visibility == Visibility.Visible, "enum input is visible");
            choices.SelectedIndex = Array.IndexOf(blendRow.Choices, "Multiply");
            await Task.Yield();
            Invoke(Field<Button>("ApplyTemporaryButton"));
            await WaitUntilAsync(() => opacity.BlendMode.ToString() == "Multiply" &&
                opacity.BaseValues.BlendMode.ToString() == "Normal", "apply enum override without editing the configuration");
            Invoke(Field<Button>("ClearTemporaryButton"));
            await WaitUntilAsync(() => !opacity.HasTemporaryValues && choices.SelectedItem is "Normal", "reset enum selection");
            await CloseDetailsAsync();
            var foreground = new ForegroundFeatureSettings { Foreground = new SolidColorBrush(Windows.UI.Colors.White) };
            component.Features.Add(new FeatureInfo { Id = "omls.features.appearance.foreground", Settings = foreground });
            await WaitUntilAsync(() => panel.FindDescendants().OfType<Button>().Any(button =>
                button.DataContext is ManagedPropertyRow { Name: nameof(ForegroundFeatureSettings.Foreground) }), "brush row");
            var foregroundButton = panel.FindDescendants().OfType<Button>().Single(button =>
                button.DataContext is ManagedPropertyRow { Name: nameof(ForegroundFeatureSettings.Foreground) });
            foregroundButton.StartBringIntoView();
            await Task.Delay(280);
            Invoke(foregroundButton);
            await WaitUntilAsync(() => details.IsLoaded && details.Content == foregroundButton.DataContext, "open brush details");
            var setNull = Field<CheckBox>("TemporaryNull");
            await WaitUntilAsync(() => setNull.Visibility == Visibility.Visible, "nullable brush input");
            setNull.IsChecked = true;
            await WaitUntilAsync(() => !Field<TextBox>("TemporaryInputBox").IsEnabled, "disable text on explicit null");
            Invoke(Field<Button>("ApplyTemporaryButton"));
            await WaitUntilAsync(() => foreground.HasTemporaryValues && foreground.Foreground == null, "apply explicit null");
            await CapturePanelAsync(details, "managed-properties-null.png");
            Invoke(Field<Button>("ClearTemporaryButton"));
            await WaitUntilAsync(() => !foreground.HasTemporaryValues && foreground.Foreground != null && setNull.IsChecked == false,
                "clear restores the base brush");
            await CloseDetailsAsync();
            Log("Enum choices and explicit null overrides");
            text.ClearTemporaryValue(TextComponentSettings.TextProperty);
            await WaitUntilAsync(() => Displays(nameof(opacity.Opacity), "0.6", "0.6") && Displays(nameof(text.Text), "晚安", "晚安"),
                "clearing overrides restores edited values");
            model.Select(layer);
            await WaitUntilAsync(() => Displays(nameof(LayerSettings.Name), layer.Name, layer.Name)
                && !Displays(nameof(text.Text), "晚安", "晚安"), "selection replaces debug groups");
            settings.IsDebugOptionsEnabled = false;
            await WaitUntilAsync(() => Entry() == null && !dock.IsOpen(panelId) && !panel.IsLoaded, "turning off debugging removes the panel");
            Require(registry.Find(panelId) == null && settings.EditorDockLayout.Find(panelId)?.IsOpen == true,
                "disabling debugging preserves the open layout without exposing the registration");
            model.Select(component);
            text.BaseValues.Text = "重新选择";
            settings.IsDebugOptionsEnabled = true;
            await WaitUntilAsync(() => dock.IsOpen(panelId) && panel.IsLoaded && pane.Item?.Id == panelId
                && Displays(nameof(text.Text), "重新选择", "重新选择"), "reopening restores the cached panel and current selection");
            var more = (Button)dock.FindName("MorePanels");
            dock.Remove(pane.Item!);
            await WaitUntilAsync(() => !panel.IsLoaded && Entry() == null && more.Visibility == Visibility.Visible,
                "a manually hidden debug panel can be restored while debugging");
            settings.IsDebugOptionsEnabled = false;
            await WaitUntilAsync(() => registry.Find(panelId) == null && !registry.Panels.Any(item => item.Info.Id == panelId)
                && more.Visibility == Visibility.Collapsed && !dock.IsOpen(panelId), "debug panel unavailable in restore menu");
            Log("Debug panel visibility, selection, values, narrow layout, details, layout restoration and restore-menu filtering");
        }
        catch (Exception error)
        {
            Log($"Debug panel check failed: {error}");
            throw;
        }
        finally
        {
            rightColumn.Width = originalWidth;
            model.Select(model.Scene!);
            component.Features.Clear();
            layer.Children.Remove(component);
            settings.IsDebugOptionsEnabled = false;
            settings.EditorDockLayout = previousLayout;
        }
    }

    private static async Task CapturePanelAsync(FrameworkElement element, string name)
    {
        await Task.Delay(180);
        element.UpdateLayout();
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(element);
        Require(bitmap.PixelWidth > 0 && bitmap.PixelHeight > 0, $"nonempty capture of {name}");
        var file = await ApplicationData.Current.LocalFolder.CreateFileAsync(name, CreationCollisionOption.ReplaceExisting);
        using var stream = await file.OpenAsync(FileAccessMode.ReadWrite);
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, (await bitmap.GetPixelsAsync()).ToArray());
        await encoder.FlushAsync();
    }
}
