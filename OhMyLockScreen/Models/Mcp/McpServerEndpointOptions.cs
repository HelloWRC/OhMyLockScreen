using OhMyLockScreen.Shared.Models.Mcp;

namespace OhMyLockScreen.Models.Mcp;

public sealed class McpServerEndpointOptions
{
    public string Host { get; init; } = McpHttpQueueProtocol.DefaultHost;

    public int Port { get; init; } = McpHttpQueueProtocol.DefaultPort;

    public string Path { get; init; } = McpHttpQueueProtocol.DefaultPath;

    public string NormalizedPath => NormalizePath(Path);

    public string EndpointUrl => $"http://{Host}:{Port}{NormalizedPath}";

    public string UrlPrefix => EndpointUrl + "/";

    private static string NormalizePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        var trimmed = path.Trim();
        if (!trimmed.StartsWith('/'))
        {
            trimmed = "/" + trimmed;
        }

        return trimmed.TrimEnd('/');
    }
}
