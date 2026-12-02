using FluentIcons.Common;
using OhMyLockScreen.Shared.Abstractions.Models.Ruleset;
using Windows.UI.Xaml;

namespace OhMyLockScreen.Shared.Models.Ruleset;

public enum RulesetLogicalMode { Or, And }

public interface IRuleState
{
    int State { get; }
}

public sealed class RuleRegistryInfo
{
    public RuleRegistryInfo(string id, string name, string glyph, Type? settingsType, Type? controlType)
    {
        if (settingsType != null && !typeof(IRuleSettings).IsAssignableFrom(settingsType))
        {
            throw new ArgumentException($"规则设置类型 {settingsType.FullName} 必须实现 {nameof(IRuleSettings)}。", nameof(settingsType));
        }

        Id = id;
        Name = string.IsNullOrEmpty(name) ? id : name;
        Glyph = glyph;
        SettingsType = settingsType;
        SettingsControlType = controlType;
    }

    public string Id { get; }
    public string Name { get; }
    public string Glyph { get; }
    public Icon? FluentIcon { get; init; }
    public Icon IconName => FluentIcon.GetValueOrDefault();
    public Visibility FluentVisibility => FluentIcon.HasValue ? Visibility.Visible : Visibility.Collapsed;
    public Visibility GlyphVisibility => FluentIcon.HasValue ? Visibility.Collapsed : Visibility.Visible;
    public Type? SettingsType { get; }
    public Type? SettingsControlType { get; }
    public delegate bool HandleDelegate(IRuleSettings? settings);
    internal HandleDelegate? Handle { get; set; }
}
