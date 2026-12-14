namespace OhMyLockScreen.Controls.Components;

public sealed partial class DateSettingsControl : DateSettingsControlBase
{
    public DateSettingsControl() => InitializeComponent();
    protected override void OnSettingsChanged() => Bindings.Update();
}
