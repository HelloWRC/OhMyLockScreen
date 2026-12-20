using FluentIcons.Common;
using OhMyLockScreen.Core;
using OhMyLockScreen.Core.Attributes.Serialization;
using OhMyLockScreen.Shared.Abstractions.Controls.Scene;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Attributes.Scene;
using Windows.UI.Xaml.Controls;

namespace Week;

[AutoJsonTypeName("dev.example.week.settings")]
public sealed class WeekSettings : IComponentSettings;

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
