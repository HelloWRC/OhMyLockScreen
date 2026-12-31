using OhMyLockScreen.Core.Helpers;
using Windows.UI.Xaml.Media;

namespace OhMyLockScreen.Shared.Helpers.Serialization;

public static class UwpConfiguration
{
    public static void Initialize()
    {
        ConfigureFileHelper.ConfigureSerialization(
            options =>
            {
                options.Converters.Add(new BrushJsonConverterFactory());
                options.Converters.Add(new PluginSettingsConverter());
            },
            type => typeof(Brush).IsAssignableFrom(type));
    }
}
