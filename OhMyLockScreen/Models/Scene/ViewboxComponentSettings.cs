using System.Collections.ObjectModel;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Attributes.Schema;
using OhMyLockScreen.Shared.Attributes.Serialization;
using OhMyLockScreen.Shared.Models.Scene;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using AlignmentX = Windows.UI.Xaml.Media.AlignmentX;
using AlignmentY = Windows.UI.Xaml.Media.AlignmentY;
using Stretch = Windows.UI.Xaml.Media.Stretch;

namespace OhMyLockScreen.Models.Scene;

[AutoJsonTypeName("omls.viewbox")]
public partial class ViewboxComponentSettings : ObservableObject, IComponentContainerSettings
{
    public const double DefaultBaseWidth = 400;
    public const double DefaultBaseHeight = 300;

    [ObservableProperty]
    private ObservableCollection<ComponentSettings> _children = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EffectiveBaseWidth))]
    [property: SchemaAnnotation("基础宽度，仅当 IsAutoBaseWidth 为 false 时生效；用于确定内容缩放前的基准宽度。", Minimum = 0, Unit = "DIP")]
    private double _baseWidth = DefaultBaseWidth;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EffectiveBaseHeight))]
    [property: SchemaAnnotation("基础高度，仅当 IsAutoBaseHeight 为 false 时生效；用于确定内容缩放前的基准高度。", Minimum = 0, Unit = "DIP")]
    private double _baseHeight = DefaultBaseHeight;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EffectiveBaseWidth))]
    [property: SchemaAnnotation("为 true 时忽略 BaseWidth，按子内容自然宽度作为基准宽度。")]
    private bool _isAutoBaseWidth;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EffectiveBaseHeight))]
    [property: SchemaAnnotation("为 true 时忽略 BaseHeight，按子内容自然高度作为基准高度。")]
    private bool _isAutoBaseHeight;

    [ObservableProperty]
    [property: SchemaAnnotation("内容缩放到外部容器的方式（None、Fill、Uniform、UniformToFill）。")]
    private Stretch _stretch = Stretch.Uniform;

    [ObservableProperty]
    [property: SchemaAnnotation("允许的缩放方向（UpOnly、DownOnly、Both）。")]
    private StretchDirection _stretchDirection = StretchDirection.Both;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EffectiveHorizontalAlignment))]
    [property: SchemaAnnotation("缩放后内容在容器内的水平对齐方式（Left、Center、Right）。")]
    private AlignmentX _alignmentX = AlignmentX.Center;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EffectiveVerticalAlignment))]
    [property: SchemaAnnotation("缩放后内容在容器内的垂直对齐方式（Top、Center、Bottom）。")]
    private AlignmentY _alignmentY = AlignmentY.Center;

    [JsonIgnore]
    public double EffectiveBaseWidth => ResolveBaseLength(BaseWidth, IsAutoBaseWidth);

    [JsonIgnore]
    public double EffectiveBaseHeight => ResolveBaseLength(BaseHeight, IsAutoBaseHeight);

    [JsonIgnore]
    public HorizontalAlignment EffectiveHorizontalAlignment => ToHorizontalAlignment(AlignmentX);

    [JsonIgnore]
    public VerticalAlignment EffectiveVerticalAlignment => ToVerticalAlignment(AlignmentY);

    public static double ResolveBaseLength(double length, bool isAuto) =>
        isAuto || !double.IsFinite(length) || length < 0 ? double.NaN : length;

    public static HorizontalAlignment ToHorizontalAlignment(AlignmentX alignment) => alignment switch
    {
        AlignmentX.Left => HorizontalAlignment.Left,
        AlignmentX.Right => HorizontalAlignment.Right,
        _ => HorizontalAlignment.Center
    };

    public static VerticalAlignment ToVerticalAlignment(AlignmentY alignment) => alignment switch
    {
        AlignmentY.Top => VerticalAlignment.Top,
        AlignmentY.Bottom => VerticalAlignment.Bottom,
        _ => VerticalAlignment.Center
    };
}
