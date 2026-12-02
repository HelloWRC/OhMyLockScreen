using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Attributes.Schema;
using OhMyLockScreen.Shared.Attributes.Serialization;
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
public partial class WeatherComponentSettings : ObservableObject, IComponentSettings
{
    [ObservableProperty] private bool _showSummary = true;
    [ObservableProperty]
    [property: SchemaAnnotation("摘要区优先展示的气象副指标（Condition 显示天气现象文字，其余显示对应指标值）。")]
    private WeatherSummaryKind _summaryKind;
    [ObservableProperty] private bool _showAlerts = true;
    [ObservableProperty] private WeatherAlertTextMode _alertTextMode = WeatherAlertTextMode.WithoutSpecificIcon;
    [ObservableProperty] private bool _showRainTime = true;
    [ObservableProperty]
    [property: SchemaAnnotation("为 true 时对较长降水剩余时间使用约数表述（如“1小时后”而非精确分钟）。")]
    private bool _approximateLongRainTime = true;
}
