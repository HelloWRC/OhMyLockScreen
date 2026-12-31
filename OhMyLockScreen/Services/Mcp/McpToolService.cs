using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OhMyLockScreen.Services.Http;
using OhMyLockScreen.Services.Mcp.Tools;
using OhMyLockScreen.Shared.Abstractions.Services.Mcp;

namespace OhMyLockScreen.Services.Mcp;

internal sealed class McpToolService(
    McpToolCatalog catalog,
    LocalHttpServer server,
    IServiceScopeFactory scopes,
    McpToolSentryTelemetry telemetry) : IMcpToolService
{
    public IReadOnlyList<Tool> GetTools()
    {
        if (server.DesktopToken == null) return [];

        // Tool 及其注解可写，不能把注册表中的原件交给调用者。
        return catalog.Tools.Select(tool =>
            JsonSerializer.SerializeToElement(tool.ProtocolTool, McpJsonUtilities.DefaultOptions)
                .Deserialize<Tool>(McpJsonUtilities.DefaultOptions)!).ToArray();
    }

    public async Task<CallToolResult> CallToolAsync(
        string name,
        IReadOnlyDictionary<string, object?>? arguments = null,
        CancellationToken cancellationToken = default)
    {
        var desktop = server.DesktopToken ?? throw new InvalidOperationException("当前没有活动的应用桌面窗口。");
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(desktop, cancellationToken);
        var token = lifetime.Token;
        token.ThrowIfCancellationRequested();

        catalog.Tools.TryGetPrimitive(name, out var tool);
        var parameters = new CallToolRequestParams
        {
            Name = name,
            Arguments = arguments?.ToDictionary(pair => pair.Key,
                pair => JsonSerializer.SerializeToElement(pair.Value, McpJsonUtilities.DefaultOptions))
        };
        await using var scope = scopes.CreateAsyncScope();
        // SDK 的工具绑定需要 RequestContext。仅构造上下文，不启动传输或监听端口。
        await using var transport = new StreamServerTransport(Stream.Null, Stream.Null);
        await using var local = McpServer.Create(transport, new McpServerOptions(), serviceProvider: scope.ServiceProvider);
        var context = new RequestContext<CallToolRequestParams>(local,
            new JsonRpcRequest { Id = new RequestId(1), Method = "tools/call" }, parameters)
        {
            Services = scope.ServiceProvider,
            MatchedPrimitive = tool
        };
        token.ThrowIfCancellationRequested();
        try
        {
            return await telemetry.InvokeAsync(context, (request, ct) =>
            {
                if (tool == null)
                {
                    throw new McpProtocolException("未注册该 MCP 工具。", McpErrorCode.InvalidParams);
                }

                return tool.InvokeAsync(request, ct);
            }, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (McpProtocolException)
        {
            throw;
        }
        catch (McpException exception)
        {
            return McpToolResultHelper.Error(exception.Message);
        }
        catch (Exception)
        {
            // 与 MCP 服务端保持一致，普通绑定或执行异常不向模型公开内部信息。
            return McpToolResultHelper.Error($"调用工具 '{name}' 时发生错误。");
        }
    }
}
