using OhMyLockScreen.Models;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using OhMyLockScreen.Views;
using Windows.UI.Xaml.Controls;

namespace OhMyLockScreen.Services;

internal enum OobeAction
{
    Explore,
    CreateScene,
    ImportWallpaper,
    OpenShowcase
}

internal static class DesktopNavigation
{
    internal static void RestartOobe(Frame frame, Settings settings)
    {
        NavigateToRoot(frame, typeof(OobePage));
        settings.IsOobeCompleted = false;
    }

    internal static void CompleteOobe(Frame frame, Settings settings, ISceneService scenes,
        OobeAction action, bool hasPendingImports)
    {
        if (frame.Content is not OobePage)
        {
            return;
        }

        if (action == OobeAction.CreateScene && !hasPendingImports)
        {
            CreateAndEditScene(frame, scenes);
        }
        else
        {
            NavigateToRoot(frame, typeof(SceneManagerPage), action);
        }

        settings.IsOobeCompleted = true;
    }

    internal static void CreateAndEditScene(Frame frame, ISceneService scenes)
    {
        var scene = scenes.Create("新场景");
        NavigateToRoot(frame, typeof(SceneEditorPage), scene.SceneId);
    }

    internal static void LeaveEditor(Frame frame, ISceneService scenes)
    {
        scenes.FlushPending();
        if (frame.CanGoBack)
        {
            frame.GoBack();
        }
        else
        {
            NavigateToRoot(frame, typeof(SceneManagerPage));
        }
    }

    private static void NavigateToRoot(Frame frame, Type pageType, object? parameter = null)
    {
        if (!frame.Navigate(pageType, parameter))
        {
            throw new InvalidOperationException("无法打开目标页面。");
        }

        frame.BackStack.Clear();
    }
}
