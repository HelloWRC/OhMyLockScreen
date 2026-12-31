using System.Globalization;
using Humanizer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OhMyLockScreen.Core.Extensions.Rpc;
using OhMyLockScreen.Core.Plugins;
using OhMyLockScreen.Shared.Controls.Editing;
using OhMyLockScreen.Shared.Extensions.FeatureHost;
using OhMyLockScreen.Shared.Extensions.Mcp;
using OhMyLockScreen.Shared.Extensions.Registry;
using OhMyLockScreen.Shared.Extensions.Scene;
using Week.Contracts;

namespace Week;

public sealed class Plugin : PluginBase
{
    public override void Initialize(HostBuilderContext context, IServiceCollection services)
    {
        services.AddSingleton(new WeekFormatter(Info.Manifest.Id));
        services.AddMcpTools<WeekTools>();
        services.AddSettingsPage<WeekSettingsPage>();
        services.AddEditorPanel<WeekEditorPanel>();
        services.AddPropertyEditorTemplate<double>("week.badgeOpacity", "WeekBadgeOpacityTemplate");
        services.AddComponent<WeekComponent, WeekProperties>();
        services.AddPropertySearch<WeekProperties, WeekSettings>(
            new(nameof(WeekSettings.BadgeOpacity), "不透明度", Keywords: "淡化周数"),
            new("ResetOpacity", "恢复不透明度", "将周数标记恢复为完全不透明。"));
        services.AddFeature<WeekHintFeature>();
        services.AddRule("dev.example.week.weekday", "周一至周五",
            onHandle: _ => DateTime.Today.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday));
        services.AddPluginRpcService<IWeekService>(context);
        services.AddPluginRpcTarget<IWeekClient, WeekClient>(context);
    }
}

public sealed class WeekFormatter(string pluginId)
{
    public string PluginId { get; } = pluginId;
    public string Current => Format(ISOWeek.GetWeekOfYear(DateTime.Today));
    public string Format(int week) => $"第 {week.ToRoman()} 周";
}

public sealed class WeekClient(WeekFormatter formatter) : IWeekClient
{
    public Task<string> FormatWeekAsync(int week, CancellationToken cancellationToken) =>
        Task.FromResult(formatter.Format(week));
}
