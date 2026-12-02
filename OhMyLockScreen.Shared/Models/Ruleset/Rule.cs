// Adapted from ClassIsland.Core, GPL-3.0.
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Shared.Abstractions.Models;
using OhMyLockScreen.Shared.Abstractions.Models.Ruleset;
using OhMyLockScreen.Shared.Helpers.Serialization;

namespace OhMyLockScreen.Shared.Models.Ruleset;

/// <summary>
/// 代表一个规则条目。
/// </summary>
[JsonConverter(typeof(RuleJsonConverter))]
public partial class Rule : SettingsWithClientSettingsBase<IRuleSettings>, IRuleState
{
    [ObservableProperty] private bool _isReversed;
    [ObservableProperty] private string _id = "";
    private int _state;

    /// <summary>
    /// 满足状态
    /// </summary>
    [JsonIgnore]
    public int State
    {
        get => _state;
        set => SetProperty(ref _state, value);
    }
}
