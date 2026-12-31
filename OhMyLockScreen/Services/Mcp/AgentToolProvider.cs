using System.Text.Json;
using Microsoft.Extensions.AI;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using OhMyLockScreen.Shared.Abstractions.Services.Mcp;

namespace OhMyLockScreen.Services.Mcp;

internal sealed class AgentToolProvider(IMcpToolService service) : IAgentToolProvider
{
    public IReadOnlyList<AIFunction> GetTools() =>
        service.GetTools().Select(tool => new AgentFunction(service, tool)).ToArray();

    private sealed class AgentFunction(IMcpToolService service, Tool tool) : AIFunction
    {
        public override string Name { get; } = tool.Name;
        public override string Description => tool.Description ?? string.Empty;
        public override JsonElement JsonSchema => tool.InputSchema;
        public override JsonElement? ReturnJsonSchema => tool.OutputSchema;
        public override IReadOnlyDictionary<string, object?> AdditionalProperties { get; } =
            new Dictionary<string, object?> { ["mcp.tool"] = tool };

        protected override async ValueTask<object?> InvokeCoreAsync(
            AIFunctionArguments arguments, CancellationToken cancellationToken)
        {
            var result = await service.CallToolAsync(Name, arguments, cancellationToken).ConfigureAwait(false);
            if (result.IsError == true)
            {
                throw new McpException(result.Content.OfType<TextContentBlock>().FirstOrDefault()?.Text
                    ?? "MCP 工具执行失败。");
            }

            var contents = result.Content.ToAIContents();
            if (result.StructuredContent is { } data)
            {
                if (result.Content.All(block => block is TextContentBlock)) return data;
                contents.Add(new TextContent(data.GetRawText()));
            }

            return contents;
        }
    }
}
