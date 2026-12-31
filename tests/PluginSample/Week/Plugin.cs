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
using OhMyLockScreen.Shared.Extensions.Scripting;
using OhMyLockScreen.Shared.Abstractions.Services.Scripting;
using Week.Contracts;

namespace Week;

public sealed class Plugin : PluginBase
{
    public override void Initialize(HostBuilderContext context, IServiceCollection services)
    {
        services.AddSingleton(new WeekFormatter(Info.Manifest.Id));
        services.AddMcpTools<WeekTools>();
        services.AddJsDriverSource("useWeek", _ => new WeekSource(), "本地日期对应的 ISO 周数和年份。");
        services.AddJsDriverConverter<WeekInfo.JsConverter>();
        services.AddJsDriverTransform<WeekInfo, string>("formatWeek", week => $"{week.Year} · 第 {week.Number} 周");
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

[JsDriverType]
public partial record struct WeekInfo(int Year, int Number);

public sealed class WeekSource : IJsDriverSource<WeekInfo>
{
    public WeekInfo GetValue()
    {
        var today = DateTime.Today;
        return new WeekInfo(ISOWeek.GetYear(today), ISOWeek.GetWeekOfYear(today));
    }

    public IDisposable Subscribe(Action invalidate)
    {
        var current = GetValue();
        return TimeProvider.System.CreateTimer(_ =>
        {
            var next = GetValue();
            if (next == current)
            {
                return;
            }

            current = next;
            invalidate();
        }, null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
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
