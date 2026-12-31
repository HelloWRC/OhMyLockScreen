namespace OhMyLockScreen.Core.Models.Http;

public static class HttpQueueProtocol
{
    public const string DiagnosticDirectoryName = "McpHttpQueue";
    public const string DiagnosticLogFileName = "host.log";
    public const string QueueNamePrefix = "OhMyLockScreen.Http.";
    public const string DefaultHost = "localhost";
    public const string IPv4Host = "127.0.0.1";
    public const int DefaultPort = 24325;
    public const string DefaultPath = "/omls";
    public static string DefaultUrlPrefix => BuildUrlPrefix(DefaultPort);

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

    public static string BuildUrlPrefix(int port) => BuildUrlPrefix(DefaultHost, port);

    public static string BuildIPv4UrlPrefix(int port) => BuildUrlPrefix(IPv4Host, port);

    private static string BuildUrlPrefix(string host, int port)
    {
        if (port is < 1024 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port), port, "端口必须在 1024 至 65535 之间。");
        }

        return $"http://{host}:{port}{DefaultPath}/";
    }

    public static bool TryValidateLoopbackUrlPrefix(string? urlPrefix, out int port)
    {
        port = 0;
        const string localhost = "http://" + DefaultHost + ":";
        const string ipv4 = "http://" + IPv4Host + ":";
        const string prefixEnd = DefaultPath + "/";
        if (string.IsNullOrEmpty(urlPrefix) ||
            !urlPrefix.EndsWith(prefixEnd, StringComparison.Ordinal))
        {
            return false;
        }

        var portStart = urlPrefix.LastIndexOf(':') + 1;
        var prefix = urlPrefix.AsSpan(0, portStart);
        if (!prefix.SequenceEqual(localhost) && !prefix.SequenceEqual(ipv4))
        {
            return false;
        }

        var portSpan = urlPrefix.AsSpan(portStart, urlPrefix.Length - portStart - prefixEnd.Length);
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

public sealed record OpenHttpQueueRequest(string RequestId, string QueueName, string UrlPrefix);

public sealed record OpenHttpQueueResult(
    string RequestId,
    bool Success,
    string? QueueName,
    string? UrlPrefix,
    int? Win32Error,
    string? ErrorMessage);
