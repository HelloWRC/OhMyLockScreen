namespace OhMyLockScreen.Core.Models.Mcp;

public static class McpHttpQueueProtocol
{
    public const string DiagnosticDirectoryName = "McpHttpQueue";
    public const string DiagnosticLogFileName = "host.log";
    public const string QueueNamePrefix = "OhMyLockScreen.Mcp.";
    public const string DefaultHost = "localhost";
    public const int DefaultPort = 24325;
    public const string DefaultPath = "/omls/mcp";
    public const string DefaultEndpointUrl = "http://localhost:24325/omls/mcp";
    public const string DefaultUrlPrefix = "http://localhost:24325/omls/mcp/";

    public static bool IsValidRequestId(string? id)
    {
        if (string.IsNullOrEmpty(id) || id.Length != 32)
        {
            return false;
        }

        foreach (var ch in id)
        {
            var isHex = (ch is >= '0' and <= '9') || (ch is >= 'a' and <= 'f');
            if (!isHex)
            {
                return false;
            }
        }

        return true;
    }

    public static bool IsValidQueueName(string? queueName)
    {
        if (string.IsNullOrEmpty(queueName) ||
            !queueName.StartsWith(QueueNamePrefix, StringComparison.Ordinal))
        {
            return false;
        }

        return IsValidRequestId(queueName[QueueNamePrefix.Length..]);
    }

    public static string BuildUrlPrefix(int port)
    {
        if (port is < 1024 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port), port, "端口必须在 1024 至 65535 之间。");
        }

        return $"http://{DefaultHost}:{port}{DefaultPath}/";
    }

    public static bool TryValidateLoopbackUrlPrefix(string? urlPrefix, out int port)
    {
        port = 0;
        const string prefixStart = "http://localhost:";
        const string prefixEnd = DefaultPath + "/";
        if (string.IsNullOrEmpty(urlPrefix) ||
            !urlPrefix.StartsWith(prefixStart, StringComparison.Ordinal) ||
            !urlPrefix.EndsWith(prefixEnd, StringComparison.Ordinal))
        {
            return false;
        }

        var portSpan = urlPrefix.AsSpan(prefixStart.Length, urlPrefix.Length - prefixStart.Length - prefixEnd.Length);
        if (portSpan.IsEmpty || portSpan.Length > 5 || portSpan[0] == '0')
        {
            return false;
        }

        foreach (var ch in portSpan)
        {
            if (ch is < '0' or > '9')
            {
                return false;
            }
        }

        if (!int.TryParse(portSpan, out var parsed) || parsed is < 1024 or > 65535)
        {
            return false;
        }

        port = parsed;
        return true;
    }
}

public sealed record McpHttpQueueRequest(string RequestId, string QueueName, string UrlPrefix);

public sealed record McpHttpQueueResponse(
    string RequestId,
    bool Success,
    string? QueueName,
    string? UrlPrefix,
    int? Win32Error,
    string? ErrorMessage);
