using System.Reflection;
using OhMyLockScreen.Controls.Components;
using OhMyLockScreen.Models.Scene;
using OhMyLockScreen.Shared.Controls.Scene;
using OhMyLockScreen.Shared.Controls.UI;
using OhMyLockScreen.Shared.Models.Scene;
using Windows.Foundation;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media.Media3D;

namespace RenderingPreview;

public sealed partial class App
{
    private static async Task VerifyPresentersAsync()
    {
        var window = Window.Current;
        var dispatcher = window.Dispatcher;
        var previous = window.Content;
        var root = LoadTemplate<Grid>("Presenters");
        var scene = root.Children.OfType<ScenePresenter>().Single();
        var presenter = root.Children.OfType<ComponentPresenter>().Single();
        var rotation = (CompositeTransform3D)presenter.Transform3D;
        scene.Scene = new SceneSettings();
        presenter.Settings = TextSettings();

        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var storyboard = typeof(ComponentPresenter).GetField("_showCollapsed", flags)!;
        var rendering = typeof(ScenePresenter).GetField("_rotationRendering", flags)!;
        var sample = typeof(ScenePresenter).GetMethod("SampleParallaxPoint", flags)!
            .CreateDelegate<Action<Point>>(scene);
        bool ShowingCollapsed() => storyboard.GetValue(presenter) != null;
        bool Rotating() => rendering.GetValue(scene) != null;
        static ComponentSettings TextSettings() => new() { Id = TextComponent.Id, Settings = new TextComponentSettings() };

        try
        {
            window.Content = root;
            await WaitUntilAsync(() => scene.IsLoaded && scene.ActualWidth > 0 && presenter.Content is TextComponent { IsLoaded: true },
                "presenters loaded");
            using var layer = ((ISceneParallax3DHost)scene).RegisterRotation(presenter, rotation, 100, 0);
            var mask = presenter.Decorators.Elements.OfType<StripeMaskDecorator>().Single();
            var content = (TextComponent)presenter.Content;
            var wrongThread = false;
            var maskChanges = 0;
            var rotationChanges = 0;
            var maskToken = mask.RegisterPropertyChangedCallback(StripeMaskDecorator.IsMaskActiveProperty, (_, _) =>
            {
                wrongThread |= !dispatcher.HasThreadAccess;
                maskChanges++;
            });
            var angleToken = rotation.RegisterPropertyChangedCallback(CompositeTransform3D.RotationYProperty, (_, _) =>
            {
                wrongThread |= !dispatcher.HasThreadAccess;
                rotationChanges++;
            });
            try
            {
                content.Visibility = Visibility.Collapsed;
                await WaitUntilAsync(() => ShowingCollapsed() && mask.IsMaskActive && content.Visibility == Visibility.Visible,
                    "editor reveals collapsed content with stripes");
                content.ClearValue(UIElement.VisibilityProperty);
                sample(new Point(scene.ActualWidth, scene.ActualHeight / 2));
                Require(Rotating(), "pointer motion starts rotation rendering");
                await WaitUntilAsync(() => !ShowingCollapsed() && !mask.IsMaskActive && !Rotating() && rotation.RotationY < 0,
                    "base visibility restored and rotation settled");
                Require(maskChanges >= 2 && rotationChanges > 0 && !wrongThread,
                    "stripe and rotation changes run on the owning dispatcher");

                content.Visibility = Visibility.Collapsed;
                await WaitUntilAsync(ShowingCollapsed, "stripe tracking restarted");
                presenter.Settings = TextSettings();
                Require(!ShowingCollapsed() && !ReferenceEquals(content, presenter.Content), "replacement releases old stripes");
                var replacement = (TextComponent)presenter.Content;
                replacement.Visibility = Visibility.Collapsed;
                await WaitUntilAsync(() => ShowingCollapsed() && replacement.Visibility == Visibility.Visible,
                    "replacement tracks its own visibility");
                sample(new Point(0, scene.ActualHeight / 2));
                Require(Rotating(), "rotation rendering restarted");
                root.Children.Clear();
                await WaitUntilAsync(() => !scene.IsLoaded && !presenter.IsLoaded && !ShowingCollapsed() && !Rotating(),
                    "unloading stops both pending rendering subscriptions");
                Require(!wrongThread && rotation.RotationY == 0, "unload resets rotation on the owning dispatcher");
            }
            finally
            {
                mask.UnregisterPropertyChangedCallback(StripeMaskDecorator.IsMaskActiveProperty, maskToken);
                rotation.UnregisterPropertyChangedCallback(CompositeTransform3D.RotationYProperty, angleToken);
            }
        }
        finally
        {
            window.Content = previous;
        }
    }
}
