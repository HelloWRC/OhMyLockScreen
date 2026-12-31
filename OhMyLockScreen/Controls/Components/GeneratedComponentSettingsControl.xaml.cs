using OhMyLockScreen.Models.Scene;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace OhMyLockScreen.Controls.Components;

public sealed partial class GeneratedComponentSettingsControl : UserControl
{
    public GeneratedComponentSettingsControl()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(FrameworkElement sender, DataContextChangedEventArgs args)
    {
        Hint.Text = args.NewValue switch
        {
            WeatherComponentSettings => "在应用的“天气”设置中选择城市和图标包。",
            AudioSpectrumComponentSettings => "没有媒体封面时，使用“前景”特性的画刷。",
            _ => ""
        };
        Hint.Visibility = Hint.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }
}
