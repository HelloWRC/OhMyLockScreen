using System.Text.Json.Serialization;
using Windows.UI.Xaml;
using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Shared.Abstractions.Models.FeatureHost;
using OhMyLockScreen.Shared.Attributes.Schema;
using OhMyLockScreen.Shared.Helpers.Serialization;

namespace OhMyLockScreen.Models.Features.Layout;

public partial class LayoutFeatureSettings : ObservableObject, IFeatureSettings
{
    [ObservableProperty]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [property: SchemaAnnotation("固定宽度，仅当 IsAutoWidth 为 false 时生效。", Minimum = 0, Unit = "DIP")]
    private double _width;
    [ObservableProperty]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [property: SchemaAnnotation("固定高度，仅当 IsAutoHeight 为 false 时生效。", Minimum = 0, Unit = "DIP")]
    private double _height;
    [ObservableProperty]
    [property: SchemaAnnotation("为 true 时忽略 Width 并按内容或布局自适应宽度。")]
    private bool _isAutoWidth = true;
    [ObservableProperty]
    [property: SchemaAnnotation("为 true 时忽略 Height 并按内容或布局自适应高度。")]
    private bool _isAutoHeight = true;
    [ObservableProperty]
    [property: SchemaAnnotation("仅控制编辑器画布拖拽落点是否自动改写对齐方式与 Margin；不影响锁屏运行态。")]
    private bool _isAutoAlignment = true;
    [ObservableProperty]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    private VerticalAlignment _verticalAlignment;
    [ObservableProperty]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    private HorizontalAlignment _horizontalAlignment;
    [ObservableProperty]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [property: JsonConverter(typeof(ThicknessJsonConverter))]
    [property: SchemaAnnotation("外边距；在 Canvas 中以 Left/Top（对齐为 Left/Top 时）定位，在 Grid 中配合对齐决定偏移。", Unit = "DIP")]
    private Thickness _margin;
}
