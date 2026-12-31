using System.Collections.ObjectModel;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Attributes.Editing;
using OhMyLockScreen.Shared.Models;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Attributes.Schema;
using OhMyLockScreen.Core.Attributes.Serialization;
using OhMyLockScreen.Shared.Models.Scene;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Data;
using AlignmentX = Windows.UI.Xaml.Media.AlignmentX;
using AlignmentY = Windows.UI.Xaml.Media.AlignmentY;
using Stretch = Windows.UI.Xaml.Media.Stretch;

namespace OhMyLockScreen.Models.Scene;

[AutoJsonTypeName("omls.viewbox")]
[Bindable]
public partial class ViewboxComponentSettings : ManagedObject, IComponentContainerSettings
{
    public const double DefaultBaseWidth = 400;
    public const double DefaultBaseHeight = 300;

    [ObservableProperty]
    private ObservableCollection<ComponentSettings> _children = [];

    [ManagedProperty(DefaultValue = DefaultBaseWidth, Notify = new[] { nameof(EffectiveBaseWidth) })]
    [SchemaAnnotation("基础宽度，仅当 IsAutoBaseWidth 为 false 时生效；用于确定内容缩放前的基准宽度。", Minimum = 0, Unit = "DIP")]
    [EditorProperty("基础宽度", Description = "关闭自动宽度后可指定缩放前的内容宽度。")]
    [EditorEnabledWhen(nameof(IsAutoBaseWidth), false)]
    public partial double BaseWidth { get; set; }

    [ManagedProperty(DefaultValue = DefaultBaseHeight, Notify = new[] { nameof(EffectiveBaseHeight) })]
    [SchemaAnnotation("基础高度，仅当 IsAutoBaseHeight 为 false 时生效；用于确定内容缩放前的基准高度。", Minimum = 0, Unit = "DIP")]
    [EditorProperty("基础高度", Description = "关闭自动高度后可指定缩放前的内容高度。")]
    [EditorEnabledWhen(nameof(IsAutoBaseHeight), false)]
    public partial double BaseHeight { get; set; }

    [ManagedProperty(Notify = new[] { nameof(EffectiveBaseWidth) })]
    [SchemaAnnotation("为 true 时忽略 BaseWidth，按子内容自然宽度作为基准宽度。")]
    [EditorProperty(Hidden = true)]
    public partial bool IsAutoBaseWidth { get; set; }

    [ManagedProperty(Notify = new[] { nameof(EffectiveBaseHeight) })]
    [SchemaAnnotation("为 true 时忽略 BaseHeight，按子内容自然高度作为基准高度。")]
    [EditorProperty(Hidden = true)]
    public partial bool IsAutoBaseHeight { get; set; }

    [ManagedProperty(DefaultValue = Stretch.Uniform)]
    [SchemaAnnotation("内容缩放到外部容器的方式（None、Fill、Uniform、UniformToFill）。")]
    [EditorProperty("缩放模式", Description = "选择内容如何适应可用空间。", OptionsProvider = typeof(StretchOptions))]
    public partial Stretch Stretch { get; set; }

    [ManagedProperty(DefaultValue = StretchDirection.Both)]
    [SchemaAnnotation("允许的缩放方向（UpOnly、DownOnly、Both）。")]
    [EditorProperty("缩放方向", Description = "选择只允许放大、只允许缩小或双向缩放。", OptionsProvider = typeof(StretchDirectionOptions))]
    public partial StretchDirection StretchDirection { get; set; }

    [ManagedProperty(DefaultValue = AlignmentX.Center, Notify = new[] { nameof(EffectiveHorizontalAlignment) })]
    [SchemaAnnotation("缩放后内容在容器内的水平对齐方式（Left、Center、Right）。")]
    [EditorProperty("水平对齐", Description = "设置缩放后内容的水平位置。")]
    public partial AlignmentX AlignmentX { get; set; }

    [ManagedProperty(DefaultValue = AlignmentY.Center, Notify = new[] { nameof(EffectiveVerticalAlignment) })]
    [SchemaAnnotation("缩放后内容在容器内的垂直对齐方式（Top、Center、Bottom）。")]
    [EditorProperty("竖直对齐", Description = "设置缩放后内容的竖直位置。")]
    public partial AlignmentY AlignmentY { get; set; }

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
