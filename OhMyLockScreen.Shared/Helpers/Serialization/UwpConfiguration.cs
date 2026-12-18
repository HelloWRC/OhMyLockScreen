using OhMyLockScreen.Core.Helpers;
using Windows.UI.Xaml.Media;

namespace OhMyLockScreen.Shared.Helpers.Serialization;

public static class UwpConfiguration
{
    public static void Initialize()
    {
        ConfigureFileHelper.ConfigureSerialization(
            options => options.Converters.Add(new BrushJsonConverterFactory()),
            type => typeof(Brush).IsAssignableFrom(type));
    }
}
