using OhMyLockScreen.Services.WebView;
using OhMyLockScreen.ViewModels;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace OhMyLockScreen.Controls.Components;

public sealed class WallpaperEnginePropertyTemplateSelector : DataTemplateSelector
{
    public DataTemplate? BoolTemplate { get; set; }
    public DataTemplate? SliderTemplate { get; set; }
    public DataTemplate? ColorTemplate { get; set; }
    public DataTemplate? ComboTemplate { get; set; }
    public DataTemplate? TextInputTemplate { get; set; }
    public DataTemplate? FileTemplate { get; set; }
    public DataTemplate? DirectoryTemplate { get; set; }
    public DataTemplate? GroupTemplate { get; set; }
    public DataTemplate? TitleTemplate { get; set; }
    public DataTemplate? TextTemplate { get; set; }
    public DataTemplate? DividerTemplate { get; set; }

    protected override DataTemplate? SelectTemplateCore(object item)
    {
        if (item is not WallpaperEnginePropertyItem property)
        {
            return null;
        }

        return property.Kind switch
        {
            WallpaperEnginePropertyKind.Bool => BoolTemplate,
            WallpaperEnginePropertyKind.Slider => SliderTemplate,
            WallpaperEnginePropertyKind.Color => ColorTemplate,
            WallpaperEnginePropertyKind.Combo => ComboTemplate,
            WallpaperEnginePropertyKind.TextInput => TextInputTemplate,
            WallpaperEnginePropertyKind.File => FileTemplate,
            WallpaperEnginePropertyKind.Directory => DirectoryTemplate,
            WallpaperEnginePropertyKind.Group => GroupTemplate,
            WallpaperEnginePropertyKind.Title => TitleTemplate,
            WallpaperEnginePropertyKind.Text => TextTemplate,
            WallpaperEnginePropertyKind.Divider => DividerTemplate,
            _ => null
        };
    }

    protected override DataTemplate? SelectTemplateCore(object item, DependencyObject container) =>
        SelectTemplateCore(item);
}
