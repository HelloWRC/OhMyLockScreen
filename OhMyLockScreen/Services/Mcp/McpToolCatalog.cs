using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;
using OhMyLockScreen.Shared.Extensions.Mcp;

namespace OhMyLockScreen.Services.Mcp;

internal sealed class McpToolCatalog
{
    public McpServerPrimitiveCollection<McpServerTool> Tools { get; } = new(StringComparer.Ordinal);

    public McpToolCatalog(
        IEnumerable<McpToolRegistration> registrations,
        IServiceProvider services,
        ILogger<McpToolCatalog> logger)
    {
        foreach (var registration in registrations)
        {
            var type = registration.ToolType;
            try
            {
                foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static))
                {
                    if (!method.IsDefined(typeof(McpServerToolAttribute))) continue;

                    var options = new McpServerToolCreateOptions { Services = services };
                    var tool = method.IsStatic
                        ? McpServerTool.Create(method, target: null, options)
                        : McpServerTool.Create(method,
                            context => ActivatorUtilities.CreateInstance(context.Services!, type), options);

                    // 宿主先于插件注册，重名工具不能覆盖已有调用目标。
                    if (!Tools.TryAdd(tool))
                    {
                        logger.LogWarning("忽略 {Type} 的重名 MCP 工具 {Name}", type.FullName, tool.ProtocolTool.Name);
                    }
                }
            }
            catch (Exception exception)
            {
                logger.LogWarning("注册 MCP 工具类型 {Type} 失败：{ErrorType}", type.FullName, exception.GetType().Name);
            }
        }
    }
}
