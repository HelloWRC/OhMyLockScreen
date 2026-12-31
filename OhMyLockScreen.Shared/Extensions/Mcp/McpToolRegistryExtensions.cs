using Microsoft.Extensions.DependencyInjection;

namespace OhMyLockScreen.Shared.Extensions.Mcp;

public sealed record McpToolRegistration(Type ToolType);

public static class McpToolRegistryExtensions
{
    /// <summary>注册公开的 [McpServerTool] 方法，工具实例按调用从宿主服务创建。</summary>
    public static IServiceCollection AddMcpTools<T>(this IServiceCollection services) where T : class =>
        services.AddSingleton(new McpToolRegistration(typeof(T)));
}
