using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OhMyLockScreen.Core.Extensions.Rpc;
using OhMyLockScreen.Core.Plugins;
using Week.Contracts;

namespace Week.FutariNo;

public sealed class Plugin : PluginBase
{
    public override void Initialize(HostBuilderContext context, IServiceCollection services)
    {
        services.AddPluginRpcService<IWeekClient>(context);
        services.AddPluginRpcTarget<IWeekService, WeekService>(context);
    }
}

public sealed class WeekService(IWeekClient client) : IWeekService
{
    public async Task<string> GetWeekSummaryAsync(CancellationToken cancellationToken)
    {
        var today = DateTime.Today;
        var caption = await client.FormatWeekAsync(ISOWeek.GetWeekOfYear(today), cancellationToken);
        return $"{ISOWeek.GetYear(today)} 年{caption}";
    }
}
