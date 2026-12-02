using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Shared.Abstractions.Models.FeatureHost;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Attributes.Schema;
using OhMyLockScreen.Shared.Models.FeatureHost;
using System.Collections.ObjectModel;
using Windows.UI.Xaml.Controls;

namespace OhMyLockScreen.Shared.Models.Scene;

public partial class LayerSettings : ObservableObject, IFeatureContainer, ILayoutSettings, INode
{
    [ObservableProperty]
    private Guid _nodeId = Guid.NewGuid();

    [ObservableProperty]
    private string _name = "图层";
    [ObservableProperty]
    private ObservableCollection<FeatureInfo> _features = [];
    [ObservableProperty]
    private ObservableCollection<ComponentSettings> _children = [];
    [ObservableProperty]
    private LayoutKind _kind;
    [ObservableProperty]
    [property: SchemaAnnotation("子组件间距（仅 StackPanel、WrapPanel、Grid 布局生效；Canvas 忽略）。", Minimum = 0, Unit = "DIP")]
    private double _spacing = 8;
    [ObservableProperty]
    [property: SchemaAnnotation("仅 Kind=Grid 时生效的行定义集合。")]
    private ObservableCollection<GridElement> _rows = [];
    [ObservableProperty]
    [property: SchemaAnnotation("仅 Kind=Grid 时生效的列定义集合。")]
    private ObservableCollection<GridElement> _columns = [];
    [ObservableProperty]
    [property: SchemaAnnotation("仅 Kind=StackPanel 或 WrapPanel 时生效的排布方向。")]
    private Orientation _orientation;
    [ObservableProperty]
    [property: SchemaAnnotation("显隐优先级高于按规则隐藏与组件运行时隐藏；设为 false 时在编辑器与锁屏均完全折叠，且向子树继承。")]
    private bool _isVisible = true;
    [ObservableProperty]
    [property: SchemaAnnotation("为 true 时仅禁用编辑器画布内的点选、拖拽与拖放落点（树内编辑仍可用），不影响锁屏运行态，向子树继承。")]
    private bool _isLocked;

    public IEnumerable<INode> EnumerateChildren() => Children;
}
