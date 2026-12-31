using Microsoft.Extensions.AI;

namespace OhMyLockScreen.Shared.Abstractions.Services.Mcp;

public interface IAgentToolProvider
{
    IReadOnlyList<AIFunction> GetTools();
}
