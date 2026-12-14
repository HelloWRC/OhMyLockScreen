using OhMyLockScreen.Models.Scene;
using Windows.UI.Xaml;

namespace OhMyLockScreen.Controls.Components;

public sealed partial class DateSettingsControl : DateSettingsControlBase
{
    public DateSettingsControl() => InitializeComponent();
    protected override void OnSettingsChanged() => Bindings.Update();

    private Visibility InvalidFormatVisibility(string? format) =>
        DateComponentSettings.IsValidFormat(format) ? Visibility.Collapsed : Visibility.Visible;
}
