using System.Text.Json;
using ModelContextProtocol.Protocol;

namespace OhMyLockScreen.Services.Mcp.Tools;

internal static class McpToolResultHelper
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false
    };

    internal static CallToolResult JsonResult(object payload, bool isError = false) => new()
    {
        IsError = isError,
        Content =
        [
            new TextContentBlock
            {
                Text = JsonSerializer.Serialize(payload, JsonOptions)
            }
        ]
    };

    internal static CallToolResult Error(string message) => new()
    {
        IsError = true,
        Content =
        [
            new TextContentBlock
            {
                Text = message
            }
        ]
    };

    internal static string SerializeMetadata(object payload) =>
        JsonSerializer.Serialize(payload, JsonOptions);
}
