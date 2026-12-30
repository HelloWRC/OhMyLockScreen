using OhMyLockScreen.Shared.Controls.Scene;
using OhMyLockScreen.ViewModels;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace OhMyLockScreen.Controls.Editor;

public sealed partial class LockScreenAnimationSettingsControl : LockScreenAnimationSettingsControlBase
{
    public IReadOnlyList<EditorChoice<LayerEntranceAnimationPreset>> EntrancePresets { get; } =
        (EditorChoice<LayerEntranceAnimationPreset>[])
        [
            new("缩小进入（默认）", LayerEntranceAnimationPreset.ZoomOut),
            new("放大进入", LayerEntranceAnimationPreset.ZoomIn),
            new("从下方滑入", LayerEntranceAnimationPreset.SlideUp),
            new("从上方滑入", LayerEntranceAnimationPreset.SlideDown),
            new("从右侧滑入", LayerEntranceAnimationPreset.SlideLeft),
            new("从左侧滑入", LayerEntranceAnimationPreset.SlideRight),
            new("无位移动效", LayerEntranceAnimationPreset.None)
        ];

    public IReadOnlyList<EditorChoice<LayerExitAnimationPreset>> ExitPresets { get; } =
        (EditorChoice<LayerExitAnimationPreset>[])
        [
            new("向上滑出（默认）", LayerExitAnimationPreset.SlideUp),
            new("向下滑出", LayerExitAnimationPreset.SlideDown),
            new("向左滑出", LayerExitAnimationPreset.SlideLeft),
            new("向右滑出", LayerExitAnimationPreset.SlideRight),
            new("缩小退场", LayerExitAnimationPreset.ZoomOut),
            new("放大退场", LayerExitAnimationPreset.ZoomIn),
            new("无位移动效", LayerExitAnimationPreset.None)
        ];

    public LockScreenAnimationSettingsControl()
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

    private int GetEntrancePresetIndex(LayerEntranceAnimationPreset preset)
    {
        for (var i = 0; i < EntrancePresets.Count; i++)
        {
            if (EntrancePresets[i].Value == preset)
            {
                return i;
            }
        }

        return 0;
    }

    private int GetExitPresetIndex(LayerExitAnimationPreset preset)
    {
        for (var i = 0; i < ExitPresets.Count; i++)
        {
            if (ExitPresets[i].Value == preset)
            {
                return i;
            }
        }

        return 0;
    }

    private void OnEntrancePresetSelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (SettingsInternal != null
            && EntrancePresetComboBox.SelectedIndex is >= 0 and var index
            && index < EntrancePresets.Count)
        {
            Settings.BaseValues.EntrancePreset = EntrancePresets[index].Value;
        }
    }

    private void OnExitPresetSelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (SettingsInternal != null
            && ExitPresetComboBox.SelectedIndex is >= 0 and var index
            && index < ExitPresets.Count)
        {
            Settings.BaseValues.ExitPreset = ExitPresets[index].Value;
        }
    }

    private Visibility IsEntranceTimingVisible(LayerEntranceAnimationPreset preset)
        => preset == LayerEntranceAnimationPreset.None ? Visibility.Collapsed : Visibility.Visible;

    private string FormatIntensity(double intensity)
        => $"动效幅度 {intensity:0}%";
}
