using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Attributes.Schema;
using OhMyLockScreen.Shared.Attributes.Serialization;
using OhMyLockScreen.Shared.Models.Scene;
using Windows.UI.Xaml.Controls;

namespace OhMyLockScreen.Models.Scene;

[AutoJsonTypeName("omls.container")]
public partial class ContainerComponentSettings : ObservableObject, IComponentContainerSettings, ILayoutSettings
{
    [ObservableProperty]
    private ObservableCollection<ComponentSettings> _children = [];
    [ObservableProperty]
    private LayoutKind _kind = LayoutKind.StackPanel;
    [ObservableProperty]
    [property: SchemaAnnotation("子组件间距（仅 StackPanel、WrapPanel、Grid 布局生效；Canvas 忽略）。", Minimum = 0, Unit = "DIP")]
    private double _spacing = 10;
    [ObservableProperty]
    [property: SchemaAnnotation("仅 Kind=StackPanel 或 WrapPanel 时生效的排布方向。")]
    private Orientation _orientation = Orientation.Vertical;
    [ObservableProperty]
    [property: SchemaAnnotation("仅 Kind=Grid 时生效的行定义集合。")]
    private ObservableCollection<GridElement> _rows = [];
    [ObservableProperty]
    [property: SchemaAnnotation("仅 Kind=Grid 时生效的列定义集合。")]
    private ObservableCollection<GridElement> _columns = [];
}