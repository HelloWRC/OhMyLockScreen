using FluentIcons.Common;
using OhMyLockScreen.Core;
using OhMyLockScreen.Core.Attributes.Serialization;
using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Abstractions.Controls.Scene;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Attributes.Scene;
using OhMyLockScreen.Shared.Attributes.Editing;
using OhMyLockScreen.Shared.Attributes.Schema;
using OhMyLockScreen.Shared.Controls.UI;
using OhMyLockScreen.Shared.Models;
using Windows.UI.Xaml.Controls;

namespace Week;

[AutoJsonTypeName("dev.example.week.settings")]
public sealed partial class WeekSettings : ManagedObject, IComponentSettings
{
    [ManagedProperty(DefaultValue = 1d, Coerce = nameof(CoerceOpacity))]
    [EditorProperty("不透明度", Description = "调整周数标记的不透明度。", Template = "week.badgeOpacity")]
    [SchemaAnnotation("周数标记的不透明度。", Minimum = 0, Maximum = 1)]
    public partial double BadgeOpacity { get; set; }

    private static double CoerceOpacity(double value) => OpacityEffectHelper.SanitizeOpacity(value);
}

public abstract class WeekComponentBase : ComponentBase<WeekSettings>;

[ComponentInfo("dev.example.week.component", "本周周数", Icon.Calendar)]
public sealed partial class WeekComponent : WeekComponentBase
{
    public WeekComponent() => InitializeComponent();

    public string Caption => IAppHost.GetRequiredService<WeekFormatter>().Current;
}

public sealed class WeekBadge : ContentControl
{
    public WeekBadge() => DefaultStyleKey = typeof(WeekBadge);
}
