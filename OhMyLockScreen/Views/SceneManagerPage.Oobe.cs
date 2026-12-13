using OhMyLockScreen.Services;
using Windows.UI.Xaml.Navigation;

namespace OhMyLockScreen.Views;

public sealed partial class SceneManagerPage
{
    private OobeAction _pendingOobeAction;

    protected override void OnNavigatedTo(NavigationEventArgs args)
    {
        base.OnNavigatedTo(args);
        _pendingOobeAction = args.NavigationMode == NavigationMode.New && args.Parameter is OobeAction action
            ? action
            : OobeAction.Explore;
    }

    private void RunPendingOobeAction()
    {
        if (Frame is not { } frame || !ReferenceEquals(frame.Content, this))
        {
            return;
        }

        // 先消费操作，避免缓存页再次加载或导航重入时重复执行。
        var action = _pendingOobeAction;
        _pendingOobeAction = OobeAction.Explore;
        switch (action)
        {
            case OobeAction.CreateScene:
                DesktopNavigation.CreateAndEditScene(frame, _scenes);
                break;
            case OobeAction.ImportWallpaper:
                OpenWallpaperEngineDrawer();
                break;
            case OobeAction.OpenShowcase:
                _ = OpenShowcaseAsync();
                break;
        }
    }
}
