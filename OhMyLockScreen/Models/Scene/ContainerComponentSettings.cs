using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Attributes.Editing;
using OhMyLockScreen.Shared.Models;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Attributes.Schema;
using OhMyLockScreen.Core.Attributes.Serialization;
using OhMyLockScreen.Shared.Models.Scene;
using Windows.UI.Xaml.Controls;

namespace OhMyLockScreen.Models.Scene;

[AutoJsonTypeName("omls.container")]
public partial class ContainerComponentSettings : ManagedObject, IComponentContainerSettings, ILayoutSettings
{
    [ObservableProperty]
    private ObservableCollection<ComponentSettings> _children = [];

    [ManagedProperty(DefaultValue = LayoutKind.StackPanel)]
    [EditorProperty("布局方式", Description = "选择子组件的排列方式。", OptionsProvider = typeof(LayoutKindOptions))]
    public partial LayoutKind Kind { get; set; }

    [ManagedProperty(DefaultValue = 10d)]
    [SchemaAnnotation("子组件间距（仅 StackPanel、WrapPanel、Grid 布局生效；Canvas 忽略）。", Minimum = 0, Unit = "DIP")]
    [EditorProperty("间距", Description = "设置相邻子组件或网格之间的空隙。")]
    [NumberEditor(Maximum = 10000, SliderMaximum = 100)]
    [EditorVisibleWhen(nameof(Kind), LayoutKind.Canvas, NotEqual = true)]
    public partial double Spacing { get; set; }

    [ManagedProperty(DefaultValue = Orientation.Vertical)]
    [SchemaAnnotation("仅 Kind=StackPanel 或 WrapPanel 时生效的排布方向。")]
    [EditorProperty("方向", Description = "设置子组件的排列方向。", OptionsProvider = typeof(OrientationOptions))]
    public partial Orientation Orientation { get; set; }

    [ObservableProperty]
    [property: SchemaAnnotation("仅 Kind=Grid 时生效的行定义集合。")]
    private ObservableCollection<GridElement> _rows = [];

    [ObservableProperty]
    [property: SchemaAnnotation("仅 Kind=Grid 时生效的列定义集合。")]
    private ObservableCollection<GridElement> _columns = [];
}
