using CommunityToolkit.WinUI;
using CommunityToolkit.WinUI.Controls;
using Microsoft.UI.Xaml.Controls;
using OhMyLockScreen.Shared.Controls.UI;
using Windows.UI.Xaml;

namespace OhMyLockScreen.Helpers.UI;

public static class SettingsExpanderLifetime
{
    public static readonly DependencyProperty TrackProperty = DependencyProperty.RegisterAttached(
        "Track", typeof(bool), typeof(SettingsExpanderLifetime), new PropertyMetadata(false, OnTrackChanged));

    public static bool GetTrack(DependencyObject target) => (bool)target.GetValue(TrackProperty);
    public static void SetTrack(DependencyObject target, bool value) => target.SetValue(TrackProperty, value);

    private static void OnTrackChanged(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        if (target is not SettingsExpander expander) return;

        if (args.NewValue is true)
        {
            expander.Loaded += TrackRepeaters;
            expander.SizeChanged += TrackRepeaters;
        }
        else
        {
            expander.Loaded -= TrackRepeaters;
            expander.SizeChanged -= TrackRepeaters;
        }
    }

    private static void TrackRepeaters(object sender, object args)
    {
        // Expanded 早于模板内容挂载，等布局完成后再跟踪首次展开时创建的列表。
        foreach (var repeater in ((SettingsExpander)sender).FindDescendants().OfType<ItemsRepeater>())
        {
            if (!SecondaryViewShutdown.GetTrack(repeater)) SecondaryViewShutdown.SetTrack(repeater, true);
        }
    }
}
