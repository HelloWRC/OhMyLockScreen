using OhMyLockScreen.Shared.Abstractions.Controls;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace Week;

public sealed partial class WeekProperties : UserControl, IReusableSettingsControl
{
    public WeekProperties() => InitializeComponent();

    private void OnResetOpacityClick(object sender, RoutedEventArgs args)
    {
        if (DataContext is WeekSettings settings)
            settings.BaseValues.BadgeOpacity = 1;
    }
}
