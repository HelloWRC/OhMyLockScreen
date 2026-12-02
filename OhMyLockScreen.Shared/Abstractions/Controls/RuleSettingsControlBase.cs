using OhMyLockScreen.Shared.Abstractions.Models.Ruleset;

namespace OhMyLockScreen.Shared.Abstractions.Controls;

public abstract class RuleSettingsControlBase : ControlWithSettingsBase;

public abstract class RuleSettingsControlBase<TSettings> : RuleSettingsControlBase
    where TSettings : class, IRuleSettings
{
    public TSettings Settings => SettingsInternal as TSettings
        ?? throw new InvalidOperationException("规则设置尚未初始化。");
}
