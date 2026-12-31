using System.Reflection;
using CommunityToolkit.WinUI;
using OhMyLockScreen.Controls.Components;
using OhMyLockScreen.Core;
using OhMyLockScreen.Models.Features.Layout;
using OhMyLockScreen.Models.Scene;
using OhMyLockScreen.Services.Scene;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using OhMyLockScreen.Shared.Controls.Scene;
using OhMyLockScreen.Shared.Controls.Editing;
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
            var text = presenter.Settings!.GetSettings<TextComponentSettings>();
            var layout = new LayoutFeatureSettings();
            presenter.HorizontalAlignment = HorizontalAlignment.Left;
            await WaitUntilAsync(() => presenter.ActualWidth is > 0 and < 400, "text presenter measured");
            SceneLayoutEditing.SynchronizeAutoSize(layout, presenter);
            var originalWidth = layout.Width;
            text.SetTemporaryValue(TextComponentSettings.TextProperty, "X");
            await WaitUntilAsync(() => presenter.ActualWidth < originalWidth, "temporary text changes measured width");
            SceneLayoutEditing.SynchronizeAutoSize(layout, presenter);
            Require(layout.Width == originalWidth, "temporary text measurement does not update auto-size configuration");
            text.ClearTemporaryValue(TextComponentSettings.TextProperty);
            presenter.ClearValue(FrameworkElement.HorizontalAlignmentProperty);
            Log("Temporary text layout isolated from auto-size configuration");
            await VerifyDriverFramesAsync(scene);
            await VerifySiblingAutoSizeAsync(scene);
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

            await VerifyDynamicBindingsAsync(window);
        }
        finally
        {
            window.Content = previous;
        }
    }

    private static async Task VerifySiblingAutoSizeAsync(ScenePresenter scene)
    {
        var text = new TextComponentSettings { Text = "A" };
        var second = new ComponentSettings
        {
            Id = TextComponent.Id,
            Settings = new TextComponentSettings { Text = "B" },
            Features =
            [
                new() { Id = "omls.features.layout.grid", Settings = new GridLayoutFeatureSettings { Column = 1 } }
            ]
        };
        var layout = SceneLayoutEditing.GetLayout(second, create: true)!;
        layout.HorizontalAlignment = HorizontalAlignment.Stretch;
        var grid = new LayerSettings
        {
            Kind = LayoutKind.Grid,
            Columns = [new GridElement { Mode = GridElementMode.Auto }, new GridElement()],
            Children = [new ComponentSettings { Id = TextComponent.Id, Settings = text }, second]
        };
        scene.Scene!.Layers.Add(grid);
        try
        {
            ComponentPresenter? FindSecond() => scene.FindDescendants().OfType<ComponentPresenter>()
                .FirstOrDefault(item => ReferenceEquals(item.Settings, second));
            await WaitUntilAsync(() => FindSecond() is { IsLoaded: true, ActualWidth: > 100 }, "Star column measured");
            var target = FindSecond()!;
            SceneLayoutEditing.SynchronizeAutoSize(layout, target);
            var originalWidth = layout.BaseValues.Width;
            text.SetTemporaryValue(TextComponentSettings.TextProperty, "Wider Auto column");
            await WaitUntilAsync(() => target.ActualWidth > 0 && target.ActualWidth < originalWidth - 10,
                "temporary text in the Auto column shrinks the Star column");
            SceneLayoutEditing.SynchronizeAutoSize(layout, target);
            Require(layout.BaseValues.Width == originalWidth, "a sibling's temporary text changed the saved width");
            text.ClearTemporaryValue(TextComponentSettings.TextProperty);
            await WaitUntilAsync(() => SceneLayoutEditing.Round(target.ActualWidth) == originalWidth, "Star width restored");
            Log("Grid sibling override isolated from auto-size configuration");
        }
        finally
        {
            scene.Scene.Layers.Remove(grid);
        }
    }

    private static async Task<T> FindInputAsync<T>(FrameworkElement editor, string property) where T : FrameworkElement
    {
        // 面板 Loaded 时，自动生成的属性行和输入模板可能还没有加载。
        T? input = null;
        await WaitUntilAsync(() =>
        {
            var row = editor.FindDescendants().OfType<PropertyEditorRow>().SingleOrDefault(item => item.PropertyName == property);
            input = (row?.FindName("Input") as ContentControl)?.FindDescendants().OfType<T>().SingleOrDefault();
            return input is { IsLoaded: true };
        }, $"load {property} editor");
        return input!;
    }

    private static async Task VerifyDynamicBindingsAsync(Window window)
    {
        var components = IAppHost.GetRequiredService<IComponentsService>();
        var spectrum = new AudioSpectrumComponentSettings();
        spectrum.SetTemporaryValue(AudioSpectrumComponentSettings.BarCountProperty, 128);
        var spectrumPanel = components.CreateSettingsControl(new ComponentSettings
        {
            Id = AudioSpectrumComponent.Id,
            Settings = spectrum
        })!;
        window.Content = spectrumPanel;
        await WaitUntilAsync(() => spectrumPanel.IsLoaded, "spectrum editor loaded");
        var count = await FindInputAsync<DraggableNumberBox>(spectrumPanel, nameof(spectrum.BarCount));
        Require(count.Value == 64 && ReferenceEquals(spectrumPanel.DataContext, spectrum), "spectrum base value binding");
        count.Value = 96;
        await WaitUntilAsync(() => spectrum.BaseValues.BarCount == 96, "spectrum editor writes base value");
        Require(spectrum.BarCount == 128, "spectrum override retained");

        var viewbox = new ViewboxComponentSettings { BaseWidth = 300 };
        viewbox.SetTemporaryValue(ViewboxComponentSettings.BaseWidthProperty, 500);
        var viewboxPanel = components.CreateSettingsControl(new ComponentSettings
        {
            Id = ViewboxComponent.Id,
            Settings = viewbox
        })!;
        window.Content = viewboxPanel;
        await WaitUntilAsync(() => viewboxPanel.IsLoaded, "viewbox editor loaded");
        var width = await FindInputAsync<DraggableNumberBox>(viewboxPanel, nameof(viewbox.BaseWidth));
        Require(width.Value == 300, "viewbox editor reads the base width");
        width.Value = double.NaN;
        Require(viewbox.BaseValues.BaseWidth == 300, "empty width input preserves its base value");
        width.Value = 320;
        await WaitUntilAsync(() => viewbox.BaseValues.BaseWidth == 320, "viewbox editor writes the base width");
        Require(viewbox.BaseWidth == 500, "viewbox override retained");

        var media = new MediaCoverComponentSettings();
        media.SetTemporaryValue(MediaCoverComponentSettings.ShowSideDimProperty, false);
        media.SetTemporaryValue(MediaSettingsBase.HideWhenNoMediaProperty, false);
        var mediaPanel = components.CreateSettingsControl(new ComponentSettings
        {
            Id = MediaCoverComponent.Id,
            Settings = media
        })!;
        window.Content = mediaPanel;
        await WaitUntilAsync(() => mediaPanel.IsLoaded, "media editor loaded");
        var toggles = new[]
        {
            await FindInputAsync<ToggleSwitch>(mediaPanel, nameof(media.ShowSideDim)),
            await FindInputAsync<ToggleSwitch>(mediaPanel, nameof(media.HideWhenNoMedia))
        };
        Require(toggles.All(toggle => toggle.IsOn), "inherited and derived base value bindings");
        foreach (var toggle in toggles)
        {
            toggle.IsOn = false;
        }
        await WaitUntilAsync(() => !media.BaseValues.ShowSideDim && !media.BaseValues.HideWhenNoMedia, "media panel writes base values");
        media.BaseValues.ShowSideDim = true;
        media.BaseValues.HideWhenNoMedia = true;
        await WaitUntilAsync(() => toggles.All(toggle => toggle.IsOn), "media panel receives hidden base changes");
        Require(!media.ShowSideDim && !media.HideWhenNoMedia, "media overrides retained");
        Log("Spectrum, viewbox and media dynamic bindings edit independent base values");
    }
}
