using ModelContextProtocol.Protocol;

namespace OhMyLockScreen.Shared.Abstractions.Services.Mcp;

/// <summary>仅在主应用桌面窗口活动期间可用，与本地 HTTP 监听开关无关。</summary>
public interface IMcpToolService
{
    IReadOnlyList<Tool> GetTools();

    Task<CallToolResult> CallToolAsync(
        string name,
        IReadOnlyDictionary<string, object?>? arguments = null,
        CancellationToken cancellationToken = default);
}
