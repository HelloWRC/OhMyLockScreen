using System.Text.Json.Serialization;
using OhMyLockScreen.Core.Properties;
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
    public partial double FontSize { get; set; }

    [ManagedProperty]
    [SchemaAnnotation("行高；0 表示按内容自动行高，非零值启用固定 BlockLineHeight 行高。", Minimum = 0, Unit = "DIP")]
    public partial double LineHeight { get; set; }

    [ManagedProperty]
    [SchemaAnnotation("字距调整量，单位为 1/1000 em（可为负值以收紧字距）。", Unit = "1/1000 em")]
    public partial int CharacterSpacing { get; set; }

    [ManagedProperty(DefaultValue = TextAlignment.Left)]
    public partial TextAlignment TextAlignment { get; set; }

    [ManagedProperty(DefaultValue = FontStyle.Normal)]
    public partial FontStyle FontStyle { get; set; }

    [ManagedProperty(Notify = new[] { nameof(Decorations) })]
    public partial bool Underline { get; set; }

    [ManagedProperty(Notify = new[] { nameof(Decorations) })]
    public partial bool Strikethrough { get; set; }

    [JsonIgnore]
    public TextDecorations Decorations =>
        (Underline ? TextDecorations.Underline : TextDecorations.None)
        | (Strikethrough ? TextDecorations.Strikethrough : TextDecorations.None);
}
