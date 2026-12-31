using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OhMyLockScreen.Core;
using OhMyLockScreen.Models;
using OhMyLockScreen.Services.Http;
using OhMyLockScreen.Shared.Abstractions.Services.Mcp;
using OhMyLockScreen.Shared.Extensions.Http;

namespace OhMyLockScreen.Services.Mcp;

public static class McpServiceCollectionExtensions
{
    internal const string McpPath = "/omls/mcp";

    public static IServiceCollection AddMcpServerFoundation(this IServiceCollection services)
    {
        services.AddSingleton(new ConfiguredHttpRoute(
            new LocalHttpRoute("POST", McpPath, context =>
                context.RequestServices.GetRequiredService<McpStreamableHttpHandler>().HandleRequestAsync(context)),
            nameof(Settings.EnableMcpServer), settings => settings.EnableMcpServer));
        services.AddSingleton<McpToolCatalog>();
        services.AddSingleton<IMcpToolService, McpToolService>();
        services.AddSingleton<IAgentToolProvider, AgentToolProvider>();
        services.AddSingleton<McpToolSentryTelemetry>();
        services.AddSingleton<McpStreamableHttpHandler>();
        services.AddMcpServer(options =>
        {
            options.ServerInfo = new Implementation { Name = "OhMyLockScreen", Version = IAppHost.AppVersion };
        }).WithRequestFilters(filters => filters.AddCallToolFilter(next => (context, token) =>
            context.Services!.GetRequiredService<McpToolSentryTelemetry>().InvokeAsync(context, next, token)));
        services.AddOptions<McpServerOptions>().Configure<McpToolCatalog>((options, catalog) =>
            options.ToolCollection = [.. catalog.Tools]);

        return services;
    }
}
