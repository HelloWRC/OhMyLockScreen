namespace OhMyLockScreen.Controls.Editor;

public sealed partial class CameraSettingsControl : CameraSettingsControlBase
{
    public CameraSettingsControl()
    {
        InitializeComponent();
    }

    protected override void OnSettingsChanged()
    {
        if (SettingsInternal != null)
        {
            Bindings.Update();
        }
    }
}
