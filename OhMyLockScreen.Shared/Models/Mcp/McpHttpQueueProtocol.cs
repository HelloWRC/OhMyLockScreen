using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace OhMyLockScreen.Shared.Models.Mcp;

public static class McpHttpQueueProtocol
{
    public const string ParameterGroupId = "McpHttpQueue";
    public const string CommandLineArgument = "--mcp-http-queue";
    public const string RequestDirectoryName = "McpHttpQueue";
    public const string RequestFileExtension = ".request";
    public const string DiagnosticLogFileName = "host.log";
    public const string PipeNamePrefix = "OhMyLockScreen.McpQueue.";
    public const string PipePrefix = @"LOCAL\" + PipeNamePrefix;
    public const string QueueNamePrefix = "OhMyLockScreen.Mcp.";
    public const string DefaultHost = "localhost";
    public const int DefaultPort = 24325;
    public const string DefaultPath = "/omls/mcp";
    public const string DefaultEndpointUrl = "http://localhost:24325/omls/mcp";
    public const string DefaultUrlPrefix = "http://localhost:24325/omls/mcp/";
    public const int MaxMessageLineBytes = 16 * 1024;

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

    public static async Task WriteMessageLineAsync<T>(
        Stream stream,
        T value,
        JsonTypeInfo<T> typeInfo,
        CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(value, typeInfo);
        if (payload.Length + 1 > MaxMessageLineBytes)
        {
            throw new InvalidDataException("MCP 队列控制消息超出最大长度限制。");
        }

        var frame = new byte[payload.Length + 1];
        payload.CopyTo(frame, 0);
        frame[^1] = (byte)'\n';
        await stream.WriteAsync(frame, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public static async Task<T?> ReadMessageLineAsync<T>(
        Stream stream,
        JsonTypeInfo<T> typeInfo,
        CancellationToken cancellationToken)
    {
        var buffer = new byte[MaxMessageLineBytes];
        var singleByte = new byte[1];
        var count = 0;

        while (true)
        {
            var read = await stream.ReadAsync(singleByte.AsMemory(0, 1), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                if (count == 0)
                {
                    return default;
                }

                throw new InvalidDataException("MCP 队列控制消息在换行前意外结束。");
            }

            var current = singleByte[0];
            if (current == (byte)'\n')
            {
                break;
            }

            if (count >= buffer.Length)
            {
                throw new InvalidDataException("MCP 队列控制消息超出最大长度限制。");
            }

            buffer[count++] = current;
        }

        var length = count > 0 && buffer[count - 1] == (byte)'\r' ? count - 1 : count;
        if (length == 0)
        {
            throw new InvalidDataException("MCP 队列控制消息为空。");
        }

        return JsonSerializer.Deserialize(buffer.AsSpan(0, length), typeInfo);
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

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(McpHttpQueueRequest))]
[JsonSerializable(typeof(McpHttpQueueResponse))]
public partial class McpHttpQueueJsonContext : JsonSerializerContext;
