using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Shared.Abstractions.Models.Ruleset;
using OhMyLockScreen.Shared.Attributes.Serialization;

namespace OhMyLockScreen.Models.Rules;

[AutoJsonTypeName("classisland.weather.rainTime")]
public partial class RainTimeRuleSettings : ObservableObject, IRuleSettings
{
    [ObservableProperty] private double _rainTimeMinutes = 60;

    [ObservableProperty] private bool _isRemainingTime = false;
}
