using System.Collections.ObjectModel;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Attributes.Scene;
using OhMyLockScreen.Shared.Models.Scene;
using Windows.UI.Xaml.Controls;

namespace OhMyLockScreen.Controls.Components;

[ContainerComponent]
[ComponentInfo(Id, "Viewbox 容器", FluentIcons.Common.Icon.ResizeLarge, "按指定基础大小将子组件自适应缩放到容器尺寸。")]
public sealed partial class ViewboxComponent : ViewboxComponentBase
{
    public const string Id = "omls.components.viewbox";

    private static readonly ILayoutSettings FixedGridLayoutSettings = new StaticGridLayoutSettings();

    private ILayoutSettings GridLayoutSettings => FixedGridLayoutSettings;

    public ViewboxComponent() => InitializeComponent();

    protected override void OnSettingsChanged() => Bindings.Update();

    private sealed class StaticGridLayoutSettings : ILayoutSettings
    {
        public LayoutKind Kind { get => LayoutKind.Grid; set { } }

        public double Spacing { get => 0; set { } }

        public ObservableCollection<GridElement> Rows { get; } = [];

        public ObservableCollection<GridElement> Columns { get; } = [];

        public Orientation Orientation { get => Orientation.Vertical; set { } }
    }
}
