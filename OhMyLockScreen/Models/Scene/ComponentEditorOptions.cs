using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Controls.Editing;
using OhMyLockScreen.Shared.Models.Audio;
using OhMyLockScreen.Shared.Models.Media;
using OhMyLockScreen.Shared.Models.SystemStatus;
using OhMyLockScreen.Shared.Models.Weather;
using Windows.UI.Xaml.Controls;
using Stretch = Windows.UI.Xaml.Media.Stretch;

namespace OhMyLockScreen.Models.Scene;

public sealed class MediaTextFieldOptions : IEditorOptionsProvider
{
    public IEnumerable<EditorOption> GetOptions(IManagedObject source, ManagedProperty property) =>
        MediaTextFields.Options.Select(item => new EditorOption(item.Name, item.Value));
}

public sealed class MediaVariantOptions : IEditorOptionsProvider
{
    public IEnumerable<EditorOption> GetOptions(IManagedObject source, ManagedProperty property) =>
    [
        new("仅图标", MediaVariant.IconOnly),
        new("迷你", MediaVariant.Mini),
        new("精简", MediaVariant.Lite),
        new("沉浸", MediaVariant.Immersive),
        new("完整", MediaVariant.Full),
        new("沉浸完整", MediaVariant.ImmersiveFull)
    ];
}

public sealed class MediaActionOptions : IEditorOptionsProvider
{
    public IEnumerable<EditorOption> GetOptions(IManagedObject source, ManagedProperty property) =>
    [
        new("播放/暂停", MediaAction.PlayPause),
        new("上一首", MediaAction.Previous),
        new("下一首", MediaAction.Next)
    ];
}

public sealed class SpectrumDockOptions : IEditorOptionsProvider
{
    public IEnumerable<EditorOption> GetOptions(IManagedObject source, ManagedProperty property) =>
    [
        new("上", SpectrumDock.Top),
        new("下", SpectrumDock.Bottom),
        new("左", SpectrumDock.Left),
        new("右", SpectrumDock.Right)
    ];
}

public sealed class SpectrumColorSourceOptions : IEditorOptionsProvider
{
    public IEnumerable<EditorOption> GetOptions(IManagedObject source, ManagedProperty property) =>
    [
        new("媒体封面主题色", SpectrumColorSource.MediaCover),
        new("前景画刷", SpectrumColorSource.Foreground)
    ];
}

public sealed class SystemStatusKindOptions : IEditorOptionsProvider
{
    public IEnumerable<EditorOption> GetOptions(IManagedObject source, ManagedProperty property) =>
    [
        new("电量", SystemStatusKind.Battery),
        new("网络", SystemStatusKind.Network),
        new("音量", SystemStatusKind.Volume),
        new("蓝牙", SystemStatusKind.Bluetooth)
    ];
}

public sealed class WeatherSummaryKindOptions : IEditorOptionsProvider
{
    public IEnumerable<EditorOption> GetOptions(IManagedObject source, ManagedProperty property) =>
    [
        new("天气与气温", WeatherSummaryKind.Condition),
        new("湿度", WeatherSummaryKind.Humidity),
        new("风力", WeatherSummaryKind.Wind),
        new("空气质量", WeatherSummaryKind.AirQuality),
        new("气压", WeatherSummaryKind.Pressure),
        new("体感温度", WeatherSummaryKind.FeelsLike)
    ];
}

public sealed class WeatherAlertTextModeOptions : IEditorOptionsProvider
{
    public IEnumerable<EditorOption> GetOptions(IManagedObject source, ManagedProperty property) =>
    [
        new("不显示", WeatherAlertTextMode.Never),
        new("无图标时显示", WeatherAlertTextMode.WithoutSpecificIcon),
        new("总是显示", WeatherAlertTextMode.Always)
    ];
}

public sealed class StretchOptions : IEditorOptionsProvider
{
    public IEnumerable<EditorOption> GetOptions(IManagedObject source, ManagedProperty property) =>
    [
        new("无", Stretch.None),
        new("填充", Stretch.Fill),
        new("等比适应", Stretch.Uniform),
        new("等比填充", Stretch.UniformToFill)
    ];
}

public sealed class StretchDirectionOptions : IEditorOptionsProvider
{
    public IEnumerable<EditorOption> GetOptions(IManagedObject source, ManagedProperty property) =>
    [
        new("仅放大", StretchDirection.UpOnly),
        new("仅缩小", StretchDirection.DownOnly),
        new("双向", StretchDirection.Both)
    ];
}

public sealed class CountdownSourceOptions : IEditorOptionsProvider
{
    public IEnumerable<EditorOption> GetOptions(IManagedObject source, ManagedProperty property) =>
    [
        new("固定时间", CountdownSource.Fixed),
        new("周期", CountdownSource.Cycle),
        new("今天", CountdownSource.Today),
        new("本周", CountdownSource.Week)
    ];
}

public sealed class CountdownProgressModeOptions : IEditorOptionsProvider
{
    public IEnumerable<EditorOption> GetOptions(IManagedObject source, ManagedProperty property) =>
    [
        new("进度条", CountdownProgressMode.Bar),
        new("进度环", CountdownProgressMode.Ring),
        new("无", CountdownProgressMode.None)
    ];
}

public sealed class DayOfWeekOptions : IEditorOptionsProvider
{
    public IEnumerable<EditorOption> GetOptions(IManagedObject source, ManagedProperty property) =>
    [
        new("星期日", DayOfWeek.Sunday),
        new("星期一", DayOfWeek.Monday),
        new("星期二", DayOfWeek.Tuesday),
        new("星期三", DayOfWeek.Wednesday),
        new("星期四", DayOfWeek.Thursday),
        new("星期五", DayOfWeek.Friday),
        new("星期六", DayOfWeek.Saturday)
    ];
}

public sealed class LayoutKindOptions : IEditorOptionsProvider
{
    public IEnumerable<EditorOption> GetOptions(IManagedObject source, ManagedProperty property) =>
    [
        new("画布", LayoutKind.Canvas),
        new("堆叠", LayoutKind.StackPanel),
        new("环绕", LayoutKind.WrapPanel),
        new("网格", LayoutKind.Grid)
    ];
}

public sealed class OrientationOptions : IEditorOptionsProvider
{
    public IEnumerable<EditorOption> GetOptions(IManagedObject source, ManagedProperty property) =>
    [
        new("纵向", Orientation.Vertical),
        new("横向", Orientation.Horizontal)
    ];
}

public sealed class WallpaperEngineLifecycleModeOptions : IEditorOptionsProvider
{
    public IEnumerable<EditorOption> GetOptions(IManagedObject source, ManagedProperty property) =>
    [
        new("屏保（Screensaver）", WallpaperEngineLifecycleMode.Screensaver),
        new("壁纸（Wallpaper）", WallpaperEngineLifecycleMode.Wallpaper)
    ];
}
