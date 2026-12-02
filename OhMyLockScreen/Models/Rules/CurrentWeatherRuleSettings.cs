using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Shared.Abstractions.Models.Ruleset;
using OhMyLockScreen.Shared.Attributes.Schema;
using OhMyLockScreen.Shared.Attributes.Serialization;

namespace OhMyLockScreen.Models.Rules;

[AutoJsonTypeName("classisland.weather.currentWeather")]
public partial class CurrentWeatherRuleSettings : ObservableObject, IRuleSettings
{
    [ObservableProperty]
    [property: SchemaAnnotation("目标天气状态码整数（沿用 ClassIsland/中国气象编码，如 0=晴、1=多云、2=阴、7=小雨、301=雨、302=雪）。")]
    private int _weatherId = 0;

    [ObservableProperty]
    [property: SchemaAnnotation("为 false 时精确匹配状态码；为 true 时按组合天气码覆盖集合的交集模糊匹配（例如 301 可匹配各类雨）。")]
    private bool _isFuzzyMatch = false;
}
