using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Shared.Abstractions.Models.FeatureHost;
using OhMyLockScreen.Shared.Attributes.Schema;
using OhMyLockScreen.Shared.Attributes.Serialization;
using Windows.UI.Text;
using Windows.UI.Xaml;

namespace OhMyLockScreen.Models.Features.Appearance;

[AutoJsonTypeName("omls.features.appearance.text")]
public partial class TextFeatureSettings : ObservableObject, IFeatureSettings
{
    [ObservableProperty]
    [property: SchemaAnnotation("字号。", Minimum = 1, Unit = "DIP")]
    private double _fontSize = 32;

    [ObservableProperty]
    [property: SchemaAnnotation("行高；0 表示按内容自动行高，非零值启用固定 BlockLineHeight 行高。", Minimum = 0, Unit = "DIP")]
    private double _lineHeight;

    [ObservableProperty]
    [property: SchemaAnnotation("字距调整量，单位为 1/1000 em（可为负值以收紧字距）。", Unit = "1/1000 em")]
    private int _characterSpacing;

    [ObservableProperty]
    private TextAlignment _textAlignment = TextAlignment.Left;

    [ObservableProperty]
    private FontStyle _fontStyle = FontStyle.Normal;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Decorations))]
    private bool _underline;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Decorations))]
    private bool _strikethrough;

    [JsonIgnore]
    public TextDecorations Decorations =>
        (Underline ? TextDecorations.Underline : TextDecorations.None)
        | (Strikethrough ? TextDecorations.Strikethrough : TextDecorations.None);
}
