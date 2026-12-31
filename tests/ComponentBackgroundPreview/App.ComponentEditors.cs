using OhMyLockScreen.Core;
using OhMyLockScreen.Models.Scene;
using OhMyLockScreen.Models.Features.Appearance;
using OhMyLockScreen.Shared.Abstractions.Controls;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using OhMyLockScreen.Shared.Controls.Editing;
using OhMyLockScreen.Shared.Models.Media;
using OhMyLockScreen.Shared.Services.Scene;
using Windows.Storage;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace ComponentBackgroundPreview;

public sealed partial class App
{
    private async void LaunchComponentEditors()
    {
        var report = Path.Combine(ApplicationData.Current.LocalFolder.Path, "component-editors.txt");
        try
        {
            var root = (Grid)((DataTemplate)Resources["ComponentEditorPreview"]).LoadContent();
            var columns = (StackPanel)root.FindName("Editors");
            var hosts = columns.Children.Cast<ContentControl>().ToArray();
            var components = IAppHost.GetRequiredService<IComponentsService>();
            var registry = IAppHost.GetRequiredService<ComponentRegistryService>();
            Window.Current.Content = root;
            Window.Current.Activate();
            Check(registry.Registered.Count == 16, "All built-in components registered");

            var page = 0;
            foreach (var batch in registry.Registered.Chunk(hosts.Length))
            {
                foreach (var host in hosts) host.Content = null;
                for (var i = 0; i < batch.Length; i++)
                {
                    var component = batch[i].CreateSettings();
                    if (component.Settings is DateComponentSettings date)
                    {
                        date.TimeZoneId = "UTC";
                        date.UseCustomTimeZone = true;
                    }
                    var editor = components.CreateSettingsControl(component)
                        ?? throw new InvalidOperationException(batch[i].Id);
                    hosts[i].Content = editor;
                    Check(ReferenceEquals(editor.DataContext, component.Settings), batch[i].Id + " retains its settings");
                }

                await Task.Delay(250);
                root.UpdateLayout();
                foreach (var host in hosts.Where(item => item.Content != null))
                {
                    var editor = (UserControl)host.Content;
                    var rows = Descendants(editor).OfType<PropertyEditorRow>().ToDictionary(row => row.PropertyName);
                    Check(rows.Count > 0 && !Descendants(editor).OfType<TextBlock>().Any(t => t.Text == "暂不支持编辑"),
                        editor.DataContext.GetType().Name + " resolves unique editable rows");
                    ToggleSwitch Toggle(string property) => FindDropVisual<ToggleSwitch>(rows[property])!;
                    DraggableNumberBox Number(string property) => FindDropVisual<DraggableNumberBox>(rows[property])!;
                    switch (editor.DataContext)
                    {
                        case TextComponentSettings text:
                            text.SetTemporaryValue(TextComponentSettings.TextProperty, "临时文字");
                            var box = FindDropVisual<TextBox>(rows["Text"])!;
                            box.Text = "第一行\r第二行";
                            Check(box.AcceptsReturn && text.Text == "临时文字" && text.BaseValues.Text == box.Text,
                                "Multiline editing changes only the base value");
                            break;
                        case WeatherComponentSettings weather:
                            weather.SetTemporaryValue(WeatherComponentSettings.ShowSummaryProperty, true);
                            Toggle("ShowSummary").IsOn = false;
                            Check(weather.ShowSummary && !weather.BaseValues.ShowSummary &&
                                rows["SummaryKind"].Visibility == Visibility.Collapsed, "Weather conditions follow base values");
                            weather.BaseValues.ShowSummary = true;
                            weather.ShowAlerts = true;
                            weather.ShowRainTime = true;
                            break;
                        case ClockComponentSettings clock:
                            Toggle("UseCustomTimeZone").IsOn = true;
                            Check(clock.UseCustomTimeZone && clock.TimeZoneId.Length > 0 &&
                                rows["TimeZoneId"].Visibility == Visibility.Visible, "Time zone initializes and becomes editable");
                            break;
                        case DateComponentSettings date:
                            var zones = FindDropVisual<ComboBox>(rows["TimeZoneId"])!;
                            Check(date.TimeZoneId == "UTC" && date.UseCustomTimeZone &&
                                rows["TimeZoneId"].Visibility == Visibility.Visible && zones.SelectedValue as string == "UTC",
                                "Opening the date editor preserves the stored time zone");
                            var format = FindDropVisual<TextBox>(rows["Format"])!;
                            var warning = (TextBlock)editor.FindName("InvalidFormatText");
                            var savedFormat = format.Text;
                            format.Text = "yyyy'";
                            Check(warning.Visibility == Visibility.Visible, "Invalid date format shows a warning");
                            format.Text = savedFormat;
                            Check(warning.Visibility == Visibility.Collapsed, "Valid date format clears the warning");
                            break;
                        case MediaTextComponentSettings mediaText:
                            var selector = FindDropVisual<ComboBox>(rows["Field"])!;
                            selector.SelectedIndex = 1;
                            Toggle("HideWhenNoMedia").IsOn = false;
                            Check(mediaText.Field == MediaTextField.Artist && !mediaText.HideWhenNoMedia,
                                "Media choice and inherited toggle both write through");
                            break;
                        case AudioSpectrumComponentSettings spectrum:
                            Number("BarCount").Value = 80;
                            Number("Gap").Value = 1.5;
                            Check(spectrum.BarCount == 80 && spectrum.Gap == 1.5 && Number("Sensitivity").Step == 0.1,
                                "Spectrum count and fractional values");
                            break;
                        case SystemStatusComponentSettings status:
                            Number("IconSize").Value = 36;
                            Check(status.IconSize == 36, "System status size");
                            break;
                        case ContainerComponentSettings container:
                            container.Kind = LayoutKind.Grid;
                            Check(rows["Spacing"].Visibility == Visibility.Visible &&
                                rows["Orientation"].Parent is StackPanel { Visibility: Visibility.Collapsed },
                                "Grid hides orientation and retains spacing");
                            break;
                        case ViewboxComponentSettings viewbox:
                            viewbox.IsAutoBaseHeight = true;
                            Check(!Number("BaseHeight").IsEnabled && Number("BaseWidth").IsEnabled, "Independent auto sizing");
                            break;
                        case VideoComponentSettings video:
                            Toggle("PlayOnce").IsOn = true;
                            Check(video.PlayOnce && !rows.ContainsKey("BlobId") && !rows.ContainsKey("FileName"),
                                "Video options preserve dedicated asset handling");
                            break;
                        case WebView2ComponentSettings web:
                            var address = (TextBox)editor.FindName("AddressTextBox");
                            address.Focus(FocusState.Programmatic);
                            address.Text = "https://example.com/";
                            Check(string.IsNullOrEmpty(web.Uri), "Editing the address does not trigger navigation");
                            Toggle("AllowInteraction").Focus(FocusState.Programmatic);
                            await Task.Delay(100);
                            Check(web.Uri == address.Text, "Leaving the address field commits its value");
                            Toggle("AllowInteraction").IsOn = true;
                            Check(web.AllowInteraction && !rows.ContainsKey("PackageBlobId"), "Web settings preserve package handling");
                            break;
                    }
                }
                await Task.Delay(100);
                await CaptureAsync(columns, $"component-editors-{++page}.png");

                for (var i = 0; i < batch.Length; i++)
                {
                    var editor = (UserControl)hosts[i].Content;
                    var old = editor.DataContext;
                    var rows = Descendants(editor).OfType<PropertyEditorRow>().ToArray();
                    var replacement = batch[i].CreateSettings().Settings!;
                    if (editor is ControlWithSettingsBase control) control.SetSettings(replacement);
                    editor.DataContext = replacement;
                    root.UpdateLayout();
                    var rebound = Descendants(editor).OfType<PropertyEditorRow>().ToArray();
                    Check(rows.SequenceEqual(rebound), batch[i].Id + " keeps its property rows");
                    foreach (var row in rebound)
                    {
                        var input = (ContentControl)row.FindName("Input");
                        if (input.Content is PropertyEditorValue value && !ReferenceEquals(value.Source, replacement))
                            throw new InvalidOperationException($"{batch[i].Id}.{row.PropertyName} still edits the old component");
                    }
                    if (old is TextComponentSettings first && replacement is TextComponentSettings next)
                    {
                        var box = FindDropVisual<TextBox>(editor)!;
                        first.BaseValues.Text = "旧组件";
                        Check(box.Text == next.BaseValues.Text, "The old component can no longer change the input");
                        box.Text = "新组件";
                        Check(next.BaseValues.Text == box.Text && first.BaseValues.Text == "旧组件",
                            "The reused text input writes only to the new component");
                    }
                }
            }

            var features = IAppHost.GetRequiredService<OhMyLockScreen.Shared.Abstractions.Services.FeatureHost.IFeatureService>();
            var firstBorder = new BorderFeatureSettings();
            var borderEditor = features.CreateSettingsControl(new OhMyLockScreen.Shared.Models.FeatureHost.FeatureInfo
            {
                Id = "omls.features.appearance.border",
                Settings = firstBorder
            })!;
            hosts[0].Content = borderEditor;
            await Task.Delay(150);
            var brush = FindDropVisual<OhMyLockScreen.Shared.Controls.UI.BrushEditControl>(borderEditor)!;
            var inputs = Descendants(borderEditor).OfType<DraggableNumberBox>().ToArray();
            Check(!brush.IsPopupInitialized, "The border inspector starts without a brush popup");
            brush.OpenEditor();
            await Task.Delay(120);
            var brushPopup = (Windows.UI.Xaml.Controls.Primitives.Popup)brush.FindName("EditorPopup");
            Check(brushPopup.IsOpen, "Brush editor opens before switching the data source");
            var other = new BorderFeatureSettings
            {
                BorderThickness = new Thickness(8, 9, 10, 11),
                BorderBrush = new SolidColorBrush(Windows.UI.Colors.Orange)
            };
            borderEditor.SetSettings(other);
            borderEditor.DataContext = other;
            await Task.Delay(100);
            Check(!brushPopup.IsOpen, "Rebinding dismisses the old brush editor");
            Check(inputs.Length == 12 && inputs.SequenceEqual(Descendants(borderEditor).OfType<DraggableNumberBox>()) &&
                ReferenceEquals(brush, FindDropVisual<OhMyLockScreen.Shared.Controls.UI.BrushEditControl>(borderEditor)),
                "Rebinding preserves the brush editor and all twelve geometry inputs");
            Check(inputs[0].Value == 8 && inputs[1].Value == 9 && ReferenceEquals(brush.Brush, other.BorderBrush),
                "Reused geometry and brush editors read the new source");
            brush.OpenEditor();
            await Task.Delay(150);
            var picker = (Microsoft.UI.Xaml.Controls.ColorPicker)brush.FindName("Picker");
            Check(brushPopup.IsOpen && picker.Color == Windows.UI.Colors.Orange,
                "Reopening the same popup picks up the replacement brush");
            picker.Color = Windows.UI.Colors.Green;
            Check(other.BorderBrush is SolidColorBrush solid && solid.Color == Windows.UI.Colors.Green &&
                !ReferenceEquals(firstBorder.BorderBrush, other.BorderBrush),
                "Reopened popup edits only the current border");
            brush.CloseEditor();
            inputs[0].Value = 23;
            firstBorder.BorderThickness = new Thickness(6);
            Check(inputs[0].Value == 23 && other.BorderThickness.Equals(new Thickness(23, 9, 10, 11)),
                "Reused component fields preserve other values and ignore the old source");
            await VerifyEditorLifecycleAsync(hosts[0]);
        }
        catch (Exception exception)
        {
            _report.Add("FAIL: " + exception);
        }
        finally
        {
            File.WriteAllLines(report, _report);
            Exit();
        }
    }
}
