using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Abstractions.Models.FeatureHost;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Attributes.Schema;
using OhMyLockScreen.Shared.Models.FeatureHost;
using System.Collections.ObjectModel;
using Windows.UI.Xaml.Controls;

namespace OhMyLockScreen.Shared.Models.Scene;

public partial class LayerSettings : ManagedObject, IFeatureContainer, ILayoutSettings, INode
{
    [ObservableProperty]
    private Guid _nodeId = Guid.NewGuid();

    [ManagedProperty(DefaultValue = "图层")]
    public partial string Name { get; set; }

    [ObservableProperty]
    private ObservableCollection<FeatureInfo> _features = [];

    [ObservableProperty]
    private ObservableCollection<ComponentSettings> _children = [];

    [ManagedProperty]
    public partial LayoutKind Kind { get; set; }

    [ManagedProperty(DefaultValue = 8d)]
    [SchemaAnnotation("子组件间距（仅 StackPanel、WrapPanel、Grid 布局生效；Canvas 忽略）。", Minimum = 0, Unit = "DIP")]
    public partial double Spacing { get; set; }

    [ObservableProperty]
    [property: SchemaAnnotation("仅 Kind=Grid 时生效的行定义集合。")]
    private ObservableCollection<GridElement> _rows = [];

    [ObservableProperty]
    [property: SchemaAnnotation("仅 Kind=Grid 时生效的列定义集合。")]
    private ObservableCollection<GridElement> _columns = [];

    [ManagedProperty]
    [SchemaAnnotation("仅 Kind=StackPanel 或 WrapPanel 时生效的排布方向。")]
    public partial Orientation Orientation { get; set; }

    [ManagedProperty(DefaultValue = true)]
    [SchemaAnnotation("显隐优先级高于按规则隐藏与组件运行时隐藏；设为 false 时在编辑器与锁屏均完全折叠，且向子树继承。")]
    public partial bool IsVisible { get; set; }

    [ManagedProperty]
    [SchemaAnnotation("为 true 时仅禁用编辑器画布内的点选、拖拽与拖放落点（树内编辑仍可用），不影响锁屏运行态，向子树继承。")]
    public partial bool IsLocked { get; set; }

    public IEnumerable<INode> EnumerateChildren() => Children;
}
