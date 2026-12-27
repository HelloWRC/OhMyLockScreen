using OhMyLockScreen.Core;
using OhMyLockScreen.Shared.Abstractions.Services.Sensors;
using Windows.UI.Xaml;

namespace OhMyLockScreen.Controls.Editor;

public sealed partial class ParallaxSettingsControl : ParallaxSettingsControlBase
{
    public ParallaxSettingsControl()
    {
        InitializeComponent();
    }

    private bool IsAttitudeParallaxAvailable =>
        IAppHost.TryGetService<IAccelerometerService>()?.IsSupported == true;

    protected override void OnSettingsChanged()
    {
        if (SettingsInternal != null)
        {
            Bindings.Update();
        }
    }

    private Visibility GetAttitudeUnsupportedHintVisibility(bool overrideStrength)
    {
        return overrideStrength && !IsAttitudeParallaxAvailable
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private string FormatPointerStrength(double strength)
    {
        return $"鼠标视差强度 {strength:0}%";
    }

    private string FormatAttitudeStrength(double strength)
    {
        return $"姿态视差强度 {strength:0}%";
    }
}
