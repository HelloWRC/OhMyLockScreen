using OhMyLockScreen.Core.Properties;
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
    public partial bool ShowSummary { get; set; }

    [ManagedProperty]
    [SchemaAnnotation("摘要区优先展示的气象副指标（Condition 显示天气现象文字，其余显示对应指标值）。")]
    public partial WeatherSummaryKind SummaryKind { get; set; }

    [ManagedProperty(DefaultValue = true)]
    public partial bool ShowAlerts { get; set; }

    [ManagedProperty(DefaultValue = WeatherAlertTextMode.WithoutSpecificIcon)]
    public partial WeatherAlertTextMode AlertTextMode { get; set; }

    [ManagedProperty(DefaultValue = true)]
    public partial bool ShowRainTime { get; set; }

    [ManagedProperty(DefaultValue = true)]
    [SchemaAnnotation("为 true 时对较长降水剩余时间使用约数表述（如“1小时后”而非精确分钟）。")]
    public partial bool ApproximateLongRainTime { get; set; }
}
