using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Attributes.Editing;
using OhMyLockScreen.Shared.Models;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Attributes.Schema;
using OhMyLockScreen.Core.Attributes.Serialization;
using OhMyLockScreen.Shared.Models.Weather;
using Windows.UI.Xaml.Data;

namespace OhMyLockScreen.Models.Scene;

public enum WeatherSummaryKind
{
    Condition,
    Humidity,
    Wind,
    AirQuality,
    Pressure,
    FeelsLike
}

[AutoJsonTypeName("omls.weather")]
[Bindable]
public partial class WeatherComponentSettings : ManagedObject, IComponentSettings
{
    [ManagedProperty(DefaultValue = true)]
    [EditorProperty("显示天气信息", Description = "显示天气摘要和选定的气象指标。")]
    public partial bool ShowSummary { get; set; }

    [ManagedProperty]
    [SchemaAnnotation("摘要区优先展示的气象副指标（Condition 显示天气现象文字，其余显示对应指标值）。")]
    [EditorProperty("天气信息类型", Description = "选择在天气摘要中显示的气象指标。", OptionsProvider = typeof(WeatherSummaryKindOptions))]
    [EditorVisibleWhen(nameof(ShowSummary), true)]
    public partial WeatherSummaryKind SummaryKind { get; set; }

    [ManagedProperty(DefaultValue = true)]
    [EditorProperty("显示预警信号", Description = "显示当前生效的天气预警。")]
    public partial bool ShowAlerts { get; set; }

    [ManagedProperty(DefaultValue = WeatherAlertTextMode.WithoutSpecificIcon)]
    [EditorProperty("显示预警类型", Description = "选择何时在预警图标旁显示预警类型。", OptionsProvider = typeof(WeatherAlertTextModeOptions))]
    [EditorVisibleWhen(nameof(ShowAlerts), true)]
    public partial WeatherAlertTextMode AlertTextMode { get; set; }

    [ManagedProperty(DefaultValue = true)]
    [EditorProperty("显示降水提示", Description = "显示预计开始或停止降水的时间。")]
    public partial bool ShowRainTime { get; set; }

    [ManagedProperty(DefaultValue = true)]
    [SchemaAnnotation("为 true 时对较长降水剩余时间使用约数表述（如“1小时后”而非精确分钟）。")]
    [EditorProperty("降雨时间取整", Description = "超过一小时的降雨倒计时以半小时为单位显示约数。")]
    [EditorVisibleWhen(nameof(ShowRainTime), true)]
    public partial bool ApproximateLongRainTime { get; set; }
}
