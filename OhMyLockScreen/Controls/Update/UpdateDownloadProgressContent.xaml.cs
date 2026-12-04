using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace OhMyLockScreen.Controls.Update;

public sealed partial class UpdateDownloadProgressContent : UserControl
{
    public static readonly DependencyProperty ProgressPercentageProperty = DependencyProperty.Register(
        nameof(ProgressPercentage),
        typeof(double),
        typeof(UpdateDownloadProgressContent),
        new PropertyMetadata(0d));

    public static readonly DependencyProperty IsIndeterminateProperty = DependencyProperty.Register(
        nameof(IsIndeterminate),
        typeof(bool),
        typeof(UpdateDownloadProgressContent),
        new PropertyMetadata(true));

    public double ProgressPercentage
    {
        get => GetValue(ProgressPercentageProperty) is double value ? value : 0d;
        set => SetValue(ProgressPercentageProperty, value);
    }

    public bool IsIndeterminate
    {
        get => GetValue(IsIndeterminateProperty) is not bool value || value;
        set => SetValue(IsIndeterminateProperty, value);
    }

    public UpdateDownloadProgressContent()
    {
        InitializeComponent();
    }
}
