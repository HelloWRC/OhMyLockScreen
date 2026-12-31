using System.Text.Json.Serialization;
using Windows.UI.Xaml;
using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Attributes.Editing;
using OhMyLockScreen.Shared.Models;
using OhMyLockScreen.Shared.Abstractions.Models.FeatureHost;
using OhMyLockScreen.Shared.Attributes.Schema;
using OhMyLockScreen.Shared.Helpers.Serialization;
using Windows.UI.Xaml.Data;

namespace OhMyLockScreen.Models.Features.Layout;

[Bindable]
public partial class LayoutFeatureSettings : ManagedObject, IFeatureSettings
{
    [ManagedProperty]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [SchemaAnnotation("固定宽度，仅当 IsAutoWidth 为 false 时生效。", Minimum = 0, Unit = "DIP")]
    [EditorProperty("宽度", Description = "关闭自动宽度后可以指定宽度。")]
    [EditorEnabledWhen(nameof(IsAutoWidth), false)]
    public partial double Width { get; set; }

    [ManagedProperty]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [SchemaAnnotation("固定高度，仅当 IsAutoHeight 为 false 时生效。", Minimum = 0, Unit = "DIP")]
    [EditorProperty("高度", Description = "关闭自动高度后可以指定高度。")]
    [EditorEnabledWhen(nameof(IsAutoHeight), false)]
    public partial double Height { get; set; }

    [ManagedProperty(DefaultValue = true)]
    [SchemaAnnotation("为 true 时忽略 Width 并按内容或布局自适应宽度。")]
    public partial bool IsAutoWidth { get; set; }

    [ManagedProperty(DefaultValue = true)]
    [SchemaAnnotation("为 true 时忽略 Height 并按内容或布局自适应高度。")]
    public partial bool IsAutoHeight { get; set; }

    [ManagedProperty(DefaultValue = true)]
    [SchemaAnnotation("仅控制编辑器画布拖拽落点是否自动改写对齐方式与 Margin；不影响锁屏运行态。")]
    [EditorProperty("自动调整对齐", Description = "拖动时根据组件位置自动调整对齐方式和边距。")]
    public partial bool IsAutoAlignment { get; set; }

    [ManagedProperty]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [EditorProperty("垂直对齐", Description = "设置元素在容器中的垂直位置。")]
    public partial VerticalAlignment VerticalAlignment { get; set; }

    [ManagedProperty]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [EditorProperty("水平对齐", Description = "设置元素在容器中的水平位置。")]
    public partial HorizontalAlignment HorizontalAlignment { get; set; }

    [ManagedProperty]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [JsonConverter(typeof(ThicknessJsonConverter))]
    [SchemaAnnotation("外边距；在 Canvas 中以 Left/Top（对齐为 Left/Top 时）定位，在 Grid 中配合对齐决定偏移。", Unit = "DIP")]
    [EditorProperty("外边距", Description = "设置元素四周与容器边缘的距离。")]
    public partial Thickness Margin { get; set; }
}
