using OhMyLockScreen.Models.Mcp;

namespace OhMyLockScreen.Abstractions.Services.Mcp;

public interface IMcpServerService
{
    McpServerState State { get; }

    string EndpointUrl { get; }

    string? LastError { get; }

    event EventHandler? StateChanged;
}
