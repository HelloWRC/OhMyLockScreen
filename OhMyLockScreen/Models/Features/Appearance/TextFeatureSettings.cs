using System.Text.Json.Serialization;
using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Attributes.Editing;
using OhMyLockScreen.Shared.Models;
using OhMyLockScreen.Shared.Abstractions.Models.FeatureHost;
using OhMyLockScreen.Shared.Attributes.Schema;
using OhMyLockScreen.Core.Attributes.Serialization;
using Windows.UI.Text;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Data;

namespace OhMyLockScreen.Models.Features.Appearance;

[AutoJsonTypeName("omls.features.appearance.text")]
[Bindable]
public partial class TextFeatureSettings : ManagedObject, IFeatureSettings
{
    [ManagedProperty(DefaultValue = 32d)]
    [SchemaAnnotation("字号。", Minimum = 1, Unit = "DIP")]
    [EditorProperty("字号", Description = "设置文字大小。")]
    [NumberEditor(Maximum = 512, Step = 1, DragPrecision = 0)]
    public partial double FontSize { get; set; }

    [ManagedProperty]
    [SchemaAnnotation("行高；0 表示按内容自动行高，非零值启用固定 BlockLineHeight 行高。", Minimum = 0, Unit = "DIP")]
    [EditorProperty("行高", Description = "设为 0 时根据文字自动计算行高。")]
    public partial double LineHeight { get; set; }

    [ManagedProperty]
    [SchemaAnnotation("字距调整量，单位为 1/1000 em（可为负值以收紧字距）。", Unit = "1/1000 em")]
    [EditorProperty("字符间距", Description = "数值为负时缩小字符之间的距离。")]
    [NumberEditor(Minimum = -1000)]
    public partial int CharacterSpacing { get; set; }

    [ManagedProperty(DefaultValue = TextAlignment.Left)]
    [EditorProperty("文本对齐", Description = "设置段落的水平对齐方式。", OptionsProvider = typeof(AlignmentsOptions))]
    public partial TextAlignment TextAlignment { get; set; }

    [ManagedProperty(DefaultValue = FontStyle.Normal)]
    [EditorProperty("字体样式", Description = "选择常规、斜体或倾斜。", OptionsProvider = typeof(FontStylesOptions))]
    public partial FontStyle FontStyle { get; set; }

    [ManagedProperty(Notify = new[] { nameof(Decorations) })]
    [EditorProperty("下划线", Description = "在文字下方绘制横线。")]
    public partial bool Underline { get; set; }

    [ManagedProperty(Notify = new[] { nameof(Decorations) })]
    [EditorProperty("删除线", Description = "在文字中间绘制横线。")]
    public partial bool Strikethrough { get; set; }

    [JsonIgnore]
    public TextDecorations Decorations =>
        (Underline ? TextDecorations.Underline : TextDecorations.None)
        | (Strikethrough ? TextDecorations.Strikethrough : TextDecorations.None);
}
