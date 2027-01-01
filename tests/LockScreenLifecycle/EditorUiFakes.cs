// Storage, model editing and routing are tested here; native XAML is verified by the UWP build.
using FluentIcons.Common;
using OhMyLockScreen.Models.Features.Animation;
using OhMyLockScreen.Models.Features.Appearance;
using OhMyLockScreen.Models.Features.Layout;
using OhMyLockScreen.Shared.Abstractions.Controls;
using OhMyLockScreen.Shared.Attributes;

namespace Windows.UI.Xaml.Controls
{
    public abstract class MenuFlyoutItemBase : Control;
}

namespace OhMyLockScreen.Views.Editor
{
    [EditorPanelInfo("omls.tree", "场景树", Icon.TextBulletListTree, EditorDockGroup.LeftTop, true)]
    public sealed partial class SceneTreePanel : EditorPanelPageBase;

    [EditorPanelInfo("omls.library", "组件库", Icon.Apps, EditorDockGroup.LeftBottom, true)]
    public sealed class ComponentLibraryPanel : EditorPanelPageBase;

    [EditorPanelInfo("omls.inspector", "属性", Icon.Options, EditorDockGroup.RightTop, true)]
    public sealed class InspectorPanel : EditorPanelPageBase;

    [EditorPanelInfo("omls.jsDrivers", "JS 驱动器", Icon.FStop, EditorDockGroup.BottomLeft)]
    public sealed class JsDriverPanel : EditorPanelPageBase;

    [EditorPanelInfo("omls.errors", "错误列表", Icon.ErrorCircle, EditorDockGroup.BottomRight)]
    public sealed class ErrorListPanel : EditorPanelPageBase;

    [EditorPanelInfo("omls.managedProperties", "托管属性", Icon.Bug, EditorDockGroup.RightBottom)]
    public sealed class ManagedPropertiesPanel : EditorPanelPageBase;
}

namespace Windows.UI.Text
{
    public static class FontWeights
    {
        public static FontWeight Normal => new() { Weight = 400 };
        public static FontWeight Bold => new() { Weight = 700 };
    }
}

namespace OhMyLockScreen
{
    public sealed partial class SceneEditorPage : Windows.UI.Xaml.Controls.Page;
}

namespace OhMyLockScreen.Services.Scene
{
    public sealed class WindowsPrimaryDisplayService : IPrimaryDisplayService
    {
        public (int Width, int Height) GetPrimaryLogicalResolution() =>
            (EditorCanvasViewport.DefaultPrimaryWidth, EditorCanvasViewport.DefaultPrimaryHeight);
    }
}

namespace OhMyLockScreen.Services.Display
{
    internal static class DisplayTopologyNative
    {
        internal static IReadOnlyList<OhMyLockScreen.Models.Display.DisplayMonitorInfo> EnumerateMonitors() => [];

        internal static double GetWindowRefreshRate(nint hwnd) => hwnd switch
        {
            1 => 60,
            2 => 165,
            _ => 0
        };
    }

    public sealed class WindowsDisplayTopologyService : IDisplayTopologyService
    {
        public event EventHandler? TopologyChanged;

        public IReadOnlyList<OhMyLockScreen.Models.Display.DisplayMonitorInfo> GetMonitors() =>
        [
            new(
                Handle: 1,
                DeviceName: @"\\.\DISPLAY1",
                DisplayIndex: 1,
                FriendlyName: "Simulated Primary",
                IsPrimary: true,
                Left: 0,
                Top: 0,
                Right: 1920,
                Bottom: 1080,
                DpiX: 96,
                DpiY: 96,
                Identity: new OhMyLockScreen.Models.Display.MonitorIdentity
                {
                    DevicePath = @"\\?\DISPLAY#SIM0001#TEST#UID1",
                    EdidManufacturerId = 0x1234,
                    EdidProductCodeId = 0x0001,
                    FriendlyName = "Simulated Primary",
                    FallbackDeviceName = @"\\.\DISPLAY1",
                    LastKnownWidth = 1920,
                    LastKnownHeight = 1080
                })
        ];

        public void Refresh() => TopologyChanged?.Invoke(this, EventArgs.Empty);
    }
}

namespace OhMyLockScreen.Controls.Editor
{
    public sealed class BackgroundSettingsControl : FeatureSettingsControlBase<BackgroundFeatureSettings>;
    public sealed class BorderSettingsControl : FeatureSettingsControlBase<BorderFeatureSettings>;
    public sealed class StrokeSettingsControl : StrokeSettingsControlBase;
    public sealed class ShadowSettingsControl : ShadowSettingsControlBase;
    public sealed class OpacitySettingsControl : OpacitySettingsControlBase;
    public sealed class ForegroundSettingsControl : FeatureSettingsControlBase<ForegroundFeatureSettings>;
    public sealed class ThemeSettingsControl : FeatureSettingsControlBase<ThemeFeatureSettings>;
    public sealed class TextFeatureSettingsControl : FeatureSettingsControlBase<TextFeatureSettings>;
    public sealed class FontSettingsControl : FeatureSettingsControlBase<FontFeatureSettings>;
    public sealed class LayoutSettingsControl : LayoutSettingsControlBase;
    public sealed class LayoutPanelSettingsControl : Windows.UI.Xaml.Controls.UserControl;
    public sealed class GridLayoutSettingsControl : FeatureSettingsControlBase<GridLayoutFeatureSettings>;
    public sealed class TransformSettingsControl : TransformSettingsControlBase;
    public sealed class CameraSettingsControl : FeatureSettingsControlBase<CameraFeatureSettings>;
    public sealed class ParallaxSettingsControl : ParallaxSettingsControlBase;
    public sealed class LockScreenAnimationSettingsControl : FeatureSettingsControlBase<LockScreenAnimationFeatureSettings>;
}

namespace OhMyLockScreen.Controls.Components
{
    public sealed class GeneratedComponentSettingsControl : Windows.UI.Xaml.Controls.UserControl;
    public sealed class ClockSettingsControl : ClockSettingsControlBase;
    public sealed class DateSettingsControl : DateSettingsControlBase;
    public sealed class CountdownSettingsControl : CountdownSettingsControlBase;
    public sealed class ContainerSettingsControl : ContainerSettingsControlBase;
    public sealed class ViewboxSettingsControl : ViewboxSettingsControlBase;
    internal sealed class TestCompiledBindings(Action update)
    {
        internal void Update() => update();
    }

    public sealed partial class TextComponent
    {
        private Windows.UI.Xaml.Controls.TextBlock TextContent { get; set; } = null!;
        private new TestCompiledBindings Bindings { get; set; } = null!;

        private void InitializeComponent()
        {
            // Stand-in for generated XAML bindings. The UWP build verifies the actual markup.
            var text = TextContent = new Windows.UI.Xaml.Controls.TextBlock();
            Content = text;
            Bindings = new TestCompiledBindings(() =>
            {
                text.SetBinding(Windows.UI.Xaml.Controls.TextBlock.TextProperty, new Windows.UI.Xaml.Data.Binding { Source = Settings, Path = new Windows.UI.Xaml.PropertyPath(nameof(Settings.Text)), Mode = Windows.UI.Xaml.Data.BindingMode.OneWay });
            });
        }
    }

    public sealed partial class CountdownComponent
    {
        private Windows.UI.Xaml.Controls.TextBlock InheritedText { get; } = new();
        internal Windows.UI.Xaml.Controls.TextBlock Prefix { get; } = new();
        internal Windows.UI.Xaml.Controls.TextBlock EventText { get; } = new();
        internal Windows.UI.Xaml.Controls.TextBlock ValueText { get; } = new();
        internal Windows.UI.Xaml.Controls.TextBlock ConnectorText { get; } = new();
        private new TestCompiledBindings Bindings { get; } = new(() => { });

        private void InitializeComponent()
        {
            Content = Prefix;
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
        }
    }

    public sealed partial class ClockComponent
    {
        private Windows.UI.Xaml.Controls.TextBlock TextContent { get; } = new();
        private new TestCompiledBindings Bindings
        {
            get;
        } = new(() =>
        {
        });

        private void InitializeComponent()
        {
            Content = TextContent;
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
        }
    }

    public sealed partial class DateComponent
    {
        private Windows.UI.Xaml.Controls.TextBlock TextContent { get; set; } = null!;
        private new TestCompiledBindings Bindings { get; set; } = null!;

        private void InitializeComponent()
        {
            var text = TextContent = new Windows.UI.Xaml.Controls.TextBlock();
            Content = text;
            Bindings = new TestCompiledBindings(() => text.SetBinding(
                Windows.UI.Xaml.Controls.TextBlock.TextProperty,
                new Windows.UI.Xaml.Data.Binding
                {
                    Source = this,
                    Path = new Windows.UI.Xaml.PropertyPath(nameof(DisplayText)),
                    Mode = Windows.UI.Xaml.Data.BindingMode.OneWay
                }));
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
        }
    }

    public sealed partial class ContainerComponent
    {
        private new TestCompiledBindings Bindings { get; set; } = null!;

        private void InitializeComponent()
        {
            var layout = new OhMyLockScreen.Shared.Controls.Scene.LayoutControl();
            Content = layout;
            Bindings = new TestCompiledBindings(() =>
            {
                layout.Settings = Settings;
                layout.ItemsSource = Settings.Children;
            });
        }
    }

    public sealed partial class ViewboxComponent
    {
        private new TestCompiledBindings Bindings { get; set; } = null!;

        private void InitializeComponent()
        {
            var layout = new OhMyLockScreen.Shared.Controls.Scene.LayoutControl();
            var viewbox = new Windows.UI.Xaml.Controls.Viewbox { Child = layout };
            var root = new Windows.UI.Xaml.Controls.Grid();
            root.Children.Add(viewbox);
            Content = root;
            Bindings = new TestCompiledBindings(() =>
            {
                viewbox.HorizontalAlignment = Settings.EffectiveHorizontalAlignment;
                viewbox.VerticalAlignment = Settings.EffectiveVerticalAlignment;
                viewbox.Stretch = Settings.Stretch;
                viewbox.StretchDirection = Settings.StretchDirection;
                layout.Width = Settings.EffectiveBaseWidth;
                layout.Height = Settings.EffectiveBaseHeight;
                layout.BlobUriConverter = BlobUriConverter;
                layout.IsEditing = IsEditing;
                layout.Settings = GridLayoutSettings;
                layout.ItemsSource = Settings.Children;
            });
        }
    }
}
