using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Shared.Attributes.Schema;

namespace OhMyLockScreen.Shared.Models.Scene;

public partial class BackgroundSettings : ObservableObject
{
    private const double DefaultParallaxStrength = 100;
    private const double DefaultAttitudeParallaxStrength = 0;

    [ObservableProperty]
    [property: SchemaAnnotation("背景模式：None 跟随系统或默认背景（预览占位），Video 使用 BlobId 对应视频，Image 使用 ImageBlobId 或系统锁屏壁纸。")]
    private BackgroundMode _mode;
    [ObservableProperty]
    [property: SchemaAnnotation("视频模式使用的场景 Blob ID，仅 Mode=Video 时生效。", Pattern = "^[0-9a-f]{64}$")]
    private string? _blobId;
    [ObservableProperty]
    [property: SchemaAnnotation("图片模式使用的场景 Blob ID；为 null 时在运行态与编辑态自动跟随当前系统锁屏壁纸。", Pattern = "^[0-9a-f]{64}$")]
    private string? _imageBlobId;
    [ObservableProperty]
    [property: SchemaAnnotation("仅 Mode=Video 时控制是否播放视频音频轨道。")]
    private bool _enableSound;
    [ObservableProperty]
    [property: SchemaAnnotation("仅 Mode=Video 时生效。视频只播放一遍，结束后保留末帧。")]
    private bool _playOnce;

    private double _parallaxStrength = DefaultParallaxStrength;
    private double _attitudeParallaxStrength = DefaultAttitudeParallaxStrength;

    [SchemaAnnotation("全局背景鼠标视差强度百分比（0 禁用，100 为标准强度，200 为双倍）；未覆写视差强度的图层会继承该值。", Minimum = 0, Maximum = 200, Unit = "%")]
    public double ParallaxStrength
    {
        get => _parallaxStrength;
        set => SetProperty(ref _parallaxStrength, double.IsFinite(value)
            ? Math.Clamp(value, 0, 200)
            : DefaultParallaxStrength);
    }

    [SchemaAnnotation("全局背景姿态视差强度百分比（默认 0 禁用，100 为标准强度，200 为双倍）；未覆写视差强度的图层会继承该值。", Minimum = 0, Maximum = 200, Unit = "%")]
    public double AttitudeParallaxStrength
    {
        get => _attitudeParallaxStrength;
        set => SetProperty(ref _attitudeParallaxStrength, double.IsFinite(value)
            ? Math.Clamp(value, 0, 200)
            : DefaultAttitudeParallaxStrength);
    }
}

public enum BackgroundMode
{
    [SchemaAnnotation("无自定义背景；编辑器与预览显示当前系统锁屏壁纸作为参考。")]
    None,
    [SchemaAnnotation("播放 BlobId 指定的本地视频作为动态背景，默认循环播放。")]
    Video,
    [SchemaAnnotation("使用 ImageBlobId 指定的图片，为空时自动读取当前系统锁屏壁纸。")]
    Image
}
