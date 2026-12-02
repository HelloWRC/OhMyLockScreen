using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Shared.Abstractions.Models.Ruleset;
using OhMyLockScreen.Shared.Attributes.Schema;
using OhMyLockScreen.Shared.Attributes.Serialization;
using OhMyLockScreen.Shared.Models.Media;

namespace OhMyLockScreen.Models.Rules;

[AutoJsonTypeName("omls.media.field")]
public partial class MediaFieldRuleSettings : ObservableObject, IRuleSettings
{
    [ObservableProperty] private MediaTextField _field;
    [ObservableProperty] private string _text = "";
    [ObservableProperty]
    [property: SchemaAnnotation("false 时按精确相等比较；true 时将 Text 作为 .NET 正则表达式匹配（含 100ms 超时保护）。")]
    private bool _useRegex;

    public bool Matches(MediaState state, DateTimeOffset now)
    {
        if (!state.HasSession) return false;
        var value = state.GetText(Field, now);
        if (!UseRegex) return value == Text;
        try
        {
            return Regex.IsMatch(value, Text, RegexOptions.None, TimeSpan.FromMilliseconds(100));
        }
        catch (ArgumentException) { return false; }
        catch (RegexMatchTimeoutException) { return false; }
    }
}
