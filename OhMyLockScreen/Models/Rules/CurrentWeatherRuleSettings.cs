using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Shared.Abstractions.Models.Ruleset;
using OhMyLockScreen.Shared.Attributes.Serialization;

namespace OhMyLockScreen.Models.Rules;

[AutoJsonTypeName("classisland.weather.currentWeather")]
public partial class CurrentWeatherRuleSettings : ObservableObject, IRuleSettings
{
    [ObservableProperty] private int _weatherId = 0;

    [ObservableProperty] private bool _isFuzzyMatch = false;
}
