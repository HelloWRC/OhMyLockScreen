using OhMyLockScreen.Shared.Abstractions.Controls;
using Windows.UI.Xaml.Controls;

namespace Week;

public sealed partial class WeekProperties : UserControl, IReusableSettingsControl
{
    public WeekProperties() => InitializeComponent();
}
