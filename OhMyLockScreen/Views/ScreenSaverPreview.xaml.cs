using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace OhMyLockScreen.Views;

public sealed partial class ScreenSaverPreview : UserControl
{
    public ScreenSaverPreview()
    {
        InitializeComponent();
    }

    private void OnViewportSizeChanged(object sender, SizeChangedEventArgs args)
    {
        var size = args.NewSize;
        if (size.Width > 0 && size.Height > 0)
            SceneHost.Width = SceneHost.Height * size.Width / size.Height;
    }
}
