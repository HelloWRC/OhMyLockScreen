using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Shared.Abstractions.Models.Ruleset;
using OhMyLockScreen.Shared.Attributes.Schema;
using OhMyLockScreen.Shared.Attributes.Serialization;

namespace OhMyLockScreen.Models.Rules;

[AutoJsonTypeName("classisland.weather.rainTime")]
public partial class RainTimeRuleSettings : ObservableObject, IRuleSettings
{
    [ObservableProperty]
    [property: SchemaAnnotation("降水时间阈值；当剩余时间满足 0 < 剩余分钟 <= 阈值 时规则成立。", Minimum = 0, Unit = "min")]
    private double _rainTimeMinutes = 60;

    [ObservableProperty]
    [property: SchemaAnnotation("false 表示距离降水开始剩余时间，true 表示正在降水且距离降水结束剩余时间。")]
    private bool _isRemainingTime = false;
}
