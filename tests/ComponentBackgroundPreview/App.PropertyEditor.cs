using System.Numerics;
using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Controls.Editor;
using OhMyLockScreen.Models.Features.Appearance;
using OhMyLockScreen.Models.Features.Layout;
using OhMyLockScreen.Shared.Attributes.Editing;
using OhMyLockScreen.Shared.Attributes.Schema;
using OhMyLockScreen.Shared.Controls.Editing;
using OhMyLockScreen.Shared.Models;
using Windows.Storage;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;

namespace ComponentBackgroundPreview;

public readonly record struct PreviewValue(int Value);

public partial class PreviewFileSettings : ManagedObject
{
    [ManagedProperty]
    [EditorProperty("图像", Template = PropertyEditorTemplates.Blob, FileTypes = new[] { ".png" })]
    public partial string? Image { get; set; }
}

public partial class PreviewSettings : ManagedObject
{
    [ManagedProperty(DefaultValue = 0.55)]
    [SchemaAnnotation(Minimum = 0, Maximum = 1)]
    [EditorProperty("不透明度", Section = "外观", Description = "调整内容的透明程度。")]
    [NumberEditor(Multiplier = 100, Unit = "%", Precision = 1)]
    public partial double Opacity { get; set; }

    [ManagedProperty(DefaultValue = true)]
    [EditorProperty("显示偏移", Section = "外观")]
    public partial bool ShowOffset { get; set; }

    [ManagedProperty]
    [EditorProperty("水平与垂直偏移", Section = "外观")]
    [EditorVisibleWhen(nameof(ShowOffset), true)]
    public partial Vector2 Offset { get; set; }

    [ManagedProperty(DefaultValue = "标题")]
    [EditorProperty("文本", Section = "内容")]
    public partial string Title { get; set; }

    [ManagedProperty]
    [EditorProperty("主题", Section = "内容", Template = "Segmented", OptionsProvider = typeof(OhMyLockScreen.Models.Features.ThemesOptions))]
    public partial ElementTheme Theme { get; set; }

    [ManagedProperty]
    [EditorProperty("示例", Section = "内容")]
    public partial PreviewValue Custom { get; set; }

    [ManagedProperty]
    [EditorProperty("指定模板", Section = "内容", Template = "preview.text")]
    public partial string? Explicit { get; set; }

    [ManagedProperty]
    [EditorProperty("文件", Section = "内容", Template = "missing")]
    public partial string? File { get; set; }

    [ManagedProperty]
    [EditorProperty("颜色", Section = "内容")]
    public partial Windows.UI.Color Color { get; set; }

    [ManagedProperty]
    [EditorProperty("多行文本", Section = "内容", Template = PropertyEditorTemplates.Multiline)]
    public partial string? Note { get; set; }

    [ManagedProperty]
    [EditorProperty(Hidden = true)]
    public partial int Hidden { get; set; }
}

public sealed partial class App
{
    private static void VerifySliderTravel(DraggableNumberBox input, int distance)
    {
        var fill = (Border)input.FindName("Progress");
        var track = (Grid)input.FindName("DragArea");
        var original = input.Value;
        var before = fill.ActualWidth;
        var displayed = original * input.Multiplier;
        for (var i = 0; i < Math.Abs(distance); i++)
            displayed = input.ApplyDragDelta(displayed, Math.Sign(distance), VirtualKeyModifiers.None);

        input.UpdateLayout();
        var travelled = fill.ActualWidth - before;
        if (Math.Abs(travelled - distance) > 2)
            throw new InvalidOperationException($"{input.Name} moved {travelled} DIP for {distance} DIP on a {track.ActualWidth} DIP track.");

        input.ApplyDragDelta(displayed, -distance, VirtualKeyModifiers.None);
        input.UpdateLayout();
        if (Math.Abs(fill.ActualWidth - before) > 1 || Math.Abs(input.Value - original) > 0.0001)
            throw new InvalidOperationException($"{input.Name} did not return to its initial position.");
    }

    private async void LaunchPropertyPreview()
    {
        var folder = ApplicationData.Current.LocalFolder;
        var report = Path.Combine(folder.Path, "property-editor.txt");
        try
        {
            File.WriteAllText(report, "Loading");
            var root = (FrameworkElement)((DataTemplate)Resources["PropertyEditorPreview"]).LoadContent();
            var settings = new PreviewSettings();
            var full = (PropertyEditor)root.FindName("Generated");
            var narrow = (PropertyEditor)root.FindName("Narrow");
            full.Source = narrow.Source = settings;
            var typography = (PropertyEditor)root.FindName("Typography");
            typography.Source = new TextFeatureSettings();
            var mixed = (OpacitySettingsControl)root.FindName("Mixed");
            var opacity = new OpacityFeatureSettings { Opacity = 0.75 };
            mixed.SetSettings(opacity);
            var layout = (LayoutSettingsControl)root.FindName("Layout");
            var size = new LayoutFeatureSettings();
            layout.SetSettings(size);
            layout.DataContext = size;
            Window.Current.Content = root;
            Window.Current.Activate();
            await Task.Delay(500);
            var rows = Descendants(full).OfType<PropertyEditorRow>().ToDictionary(row => row.PropertyName);
            var fontSize = Descendants(typography).OfType<PropertyEditorRow>()
                .Single(row => row.PropertyName == nameof(TextFeatureSettings.FontSize));
            var fontInput = FindDropVisual<DraggableNumberBox>(fontSize)!;
            var label = (TextBlock)fontSize.FindName("Label");
            var readout = (TextBlock)fontInput.FindName("Readout");
            Check(label.FontSize == 12 && label.LineHeight == 16 && readout.FontSize == 12 && readout.LineHeight == 16,
                $"Caption labels and readouts ({label.FontSize}/{label.LineHeight}, {readout.FontSize}/{readout.LineHeight})");
            Check(((Border)fontInput.FindName("Progress")).CornerRadius.TopRight > 0, "Rounded progress");
            Check(fontInput.Step == 1 && fontInput.DragPrecision == 0 &&
                fontInput.SnapDragValue(32.49, false) == 32 && fontInput.SnapDragValue(32.51, false) == 33 &&
                fontInput.SnapDragValue(32.51, true) == 33 && fontInput.Precision > 0,
                "Font size drags use integers independently of typed precision");
            Check(rows.Count == 10 && !rows.ContainsKey("Hidden") &&
                Descendants(narrow).OfType<PropertyEditorRow>().Count() == 3, "Sections and explicit hiding");
            Check(Descendants(full).OfType<TextBlock>().Count(t => Equals(t.Tag, "custom")) == 2 &&
                Descendants(full).OfType<TextBlock>().Any(t => t.Text == "暂不支持编辑"), "Custom and missing templates");
            var title = FindDropVisual<TextBox>(rows["Title"])!;
            Check(title.Text == "标题", "String default preserved");
            var note = FindDropVisual<TextBox>(rows["Note"])!;
            note.Text = "第一行\r第二行";
            Check(note.AcceptsReturn && settings.Note == note.Text, "Multiline input writes through");
            var segmented = FindDropVisual<CommunityToolkit.WinUI.Controls.Segmented>(rows["Theme"])!;
            segmented.SelectedIndex = 1;
            Check(settings.Theme == ElementTheme.Light, "Segmented enum writes through");
            var button = FindDropVisual<Button>(rows["Color"])!;
            var colors = (Microsoft.UI.Xaml.Controls.ColorPicker)((Flyout)button.Flyout).Content;
            button.Flyout.ShowAt(button);
            await Task.Delay(200);
            colors.Color = Windows.UI.Colors.CornflowerBlue;
            Check(settings.Color == colors.Color, "Flyout writes color through");
            button.Flyout.Hide();
            var number = FindDropVisual<DraggableNumberBox>(full)!;
            Check(number.SnapDragValue(55.37, false) == 55, "Percentages use whole displayed units by default");
            var second = FindDropVisual<DraggableNumberBox>(narrow)!;
            Check(number.Value == 0.55 && second.Value == 0.55, "Initial numeric binding");
            VerifySliderTravel(fontInput, 40);
            VerifySliderTravel(number, 40);
            VerifySliderTravel(second, -40);
            Check(fontInput.Value == 32 && number.Value == second.Value, "Slider travel and return at both widths");
            settings.SetTemporaryValue(PreviewSettings.OpacityProperty, 0.2);
            number.Value = 0.7;
            await Task.Delay(80);
            Check(settings.Opacity == 0.2 && settings.BaseValues.Opacity == 0.7 && second.Value == 0.7, "Independent base value");
            settings.ClearTemporaryValue(PreviewSettings.OpacityProperty);
            settings.Opacity = 0.55;
            settings.ShowOffset = false;
            Check(rows["Offset"].Visibility == Visibility.Collapsed, "Conditional visibility");
            settings.ShowOffset = true;
            var inputs = Descendants(rows["Offset"]).OfType<DraggableNumberBox>().ToArray();
            inputs[0].Value = 12;
            inputs[1].Value = 8;
            Check(settings.Offset == new Vector2(12, 8), "Vector components preserve each other");
            var width = FindDropVisual<DraggableNumberBox>(layout)!;
            Check(!width.IsEnabled && FindDropVisual<CheckBox>(layout)!.IsEnabled, "Independent suffix");
            size.IsAutoWidth = false;
            Check(width.IsEnabled, "Conditional enablement");
            Check(FindDropVisual<DraggableNumberBox>(mixed)!.Value == 0.75 &&
                FindDropVisual<ComboBox>(mixed)!.Items.Count == 22, "Mixed rows with reset and options");
            await Task.Delay(150);
            var bitmap = new RenderTargetBitmap();
            await bitmap.RenderAsync(root);
            using var stream = await (await folder.CreateFileAsync("property-editor.png",
                CreationCollisionOption.ReplaceExisting)).OpenAsync(FileAccessMode.ReadWrite);
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, (await bitmap.GetPixelsAsync()).ToArray());
            await encoder.FlushAsync();
        }
        catch (Exception exception)
        {
            _report.Add("FAIL: " + exception);
        }
        File.WriteAllLines(report, _report);
    }
}
