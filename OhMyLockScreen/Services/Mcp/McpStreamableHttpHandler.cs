using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OhMyLockScreen.Models.Mcp;

namespace OhMyLockScreen.Services.Mcp;

internal sealed class McpStreamableHttpHandler(
    McpServerEndpointOptions endpointOptions,
    McpLoopbackGuard loopbackGuard,
    IServiceProvider serviceProvider,
    IOptionsFactory<McpServerOptions> optionsFactory,
    ILoggerFactory loggerFactory,
    ILogger<McpStreamableHttpHandler> logger)
{
    private const string PerRequestMetadataProtocolVersion = "2026-07-28";

    private static readonly string[] SupportedProtocolVersions =
    [
        "2024-11-05",
        "2025-03-26",
        "2025-06-18",
        "2025-11-25",
        "2026-07-28"
    ];

    public async Task HandleRequestAsync(McpHttpContext context)
    {
        if (!loopbackGuard.TryValidate(context))
        {
            return;
        }

        if (!IsEndpointPathMatch(context.Request.Path, endpointOptions.NormalizedPath))
        {
            context.Response.StatusCode = 404;
            context.Response.Headers.ContentLength = 0;
            return;
        }

        if (!string.Equals(context.Request.Method, "POST", StringComparison.OrdinalIgnoreCase))
        {
            context.Response.StatusCode = 405;
            context.Response.Headers.Set("Allow", "POST");
            context.Response.Headers.ContentLength = 0;
            return;
        }

        if (!AcceptsStreamableHttp(context.Request.Headers.GetValues("Accept")))
        {
            await WriteJsonRpcErrorAsync(
                context,
                406,
                McpErrorCode.InvalidRequest,
                "Not Acceptable: Client must accept both application/json and text/event-stream",
                cancellationToken: context.RequestAborted).ConfigureAwait(false);
            return;
        }

        if (!HasJsonContentType(context.Request.Headers))
        {
            await WriteJsonRpcErrorAsync(
                context,
                415,
                McpErrorCode.InvalidRequest,
                "Unsupported Media Type: Content-Type must be application/json",
                cancellationToken: context.RequestAborted).ConfigureAwait(false);
            return;
        }

        if (!TryValidateProtocolVersionHeader(context.Request.Headers, out var protocolVersion, out var rejectedVersion))
        {
            var data = new JsonObject
            {
                ["supported"] = new JsonArray(SupportedProtocolVersions.Select(v => (JsonNode)JsonValue.Create(v)!).ToArray())
            };
            var errorMessage = rejectedVersion is null
                ? "Unsupported protocol version"
                : $"Unsupported protocol version: {rejectedVersion}";
            await WriteJsonRpcErrorAsync(
                context,
                400,
                McpErrorCode.UnsupportedProtocolVersion,
                errorMessage,
                data,
                context.RequestAborted).ConfigureAwait(false);
            return;
        }

        JsonRpcMessage? message;
        try
        {
            message = await JsonSerializer.DeserializeAsync(
                context.Request.Body,
                McpJsonUtilities.GetTypeInfo<JsonRpcMessage>(McpJsonUtilities.DefaultOptions),
                context.RequestAborted).ConfigureAwait(false);
        }
        catch (JsonException exception)
        {
            logger.LogDebug(exception, "MCP 请求 JSON 解析失败");
            await WriteJsonRpcErrorAsync(
                context,
                400,
                McpErrorCode.ParseError,
                "Parse error: Invalid JSON-RPC payload.",
                cancellationToken: context.RequestAborted).ConfigureAwait(false);
            return;
        }

        if (message is null)
        {
            await WriteJsonRpcErrorAsync(
                context,
                400,
                McpErrorCode.InvalidRequest,
                "Invalid Request: Request body must be a JSON-RPC message.",
                cancellationToken: context.RequestAborted).ConfigureAwait(false);
            return;
        }

        message.Context ??= new JsonRpcMessageContext();
        if (protocolVersion is not null)
        {
            message.Context.ProtocolVersion = protocolVersion;
        }

        if (context.Request.Headers.TryGetSingleValue("Mcp-Name", out var routingName) &&
            !string.IsNullOrEmpty(routingName))
        {
#pragma warning disable MCPEXP002
            message.Context.RoutingName = routingName;
#pragma warning restore MCPEXP002
        }

        var isPerRequestMetaProtocol = string.Equals(protocolVersion, PerRequestMetadataProtocolVersion, StringComparison.Ordinal);
        if (message is JsonRpcRequest)
        {
            context.Response.Headers.Set("Content-Type", "text/event-stream");
            context.Response.Headers.Set("Cache-Control", "no-cache,no-store");
        }

        await using var scope = serviceProvider.CreateAsyncScope();
        var serverOptions = optionsFactory.Create(Options.DefaultName);
        await using var transport = new StreamableHttpServerTransport(loggerFactory)
        {
            Stateless = true,
            FlowExecutionContextFromRequests = true
        };
        await using var server = McpServer.Create(transport, serverOptions, loggerFactory, scope.ServiceProvider);
        using var runCts = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        var runTask = server.RunAsync(runCts.Token);

        ValueTask OnResponseStartingAsync(JsonRpcMessage? firstMessage)
        {
            if (!context.Response.HasStarted &&
                isPerRequestMetaProtocol &&
                firstMessage is JsonRpcError error &&
                error.Error.Code is (int)McpErrorCode.UnsupportedProtocolVersion
                    or (int)McpErrorCode.HeaderMismatch
                    or (int)McpErrorCode.InvalidRequest
                    or (int)McpErrorCode.ParseError)
            {
                context.Response.StatusCode = 400;
            }

            return ValueTask.CompletedTask;
        }

        bool wroteResponse;
        var postFailed = false;
        try
        {
            wroteResponse = await transport.HandlePostRequestAsync(
                message,
                context.Response.Body,
                OnResponseStartingAsync,
                context.RequestAborted).ConfigureAwait(false);
        }
        catch
        {
            postFailed = true;
            await runCts.CancelAsync().ConfigureAwait(false);
            throw;
        }
        finally
        {
            await transport.DisposeAsync().ConfigureAwait(false);
            try
            {
                await runTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (runCts.IsCancellationRequested)
            {
            }
            catch when (postFailed)
            {
            }
        }

        if (!wroteResponse && !context.Response.HasStarted)
        {
            context.Response.Headers.Clear();
            context.Response.StatusCode = 202;
            context.Response.Headers.ContentLength = 0;
        }
    }

    private static bool IsEndpointPathMatch(string requestPath, string normalizedEndpointPath)
    {
        var normalizedRequestPath = requestPath.Length > 1 ? requestPath.TrimEnd('/') : requestPath;
        var targetPath = string.IsNullOrEmpty(normalizedEndpointPath) ? "/" : normalizedEndpointPath;
        return string.Equals(normalizedRequestPath, targetPath, StringComparison.OrdinalIgnoreCase);
    }

    private static bool AcceptsStreamableHttp(IReadOnlyList<string> acceptHeaders)
    {
        var acceptsJson = false;
        var acceptsSse = false;

        foreach (var headerValue in acceptHeaders)
        {
            foreach (var rawEntry in headerValue.Split(','))
            {
                var entry = rawEntry.Trim();
                if (entry.Length == 0)
                {
                    continue;
                }

                var semiIndex = entry.IndexOf(';');
                var mediaRange = (semiIndex >= 0 ? entry[..semiIndex] : entry).Trim();
                if (semiIndex >= 0 && IsZeroQuality(entry[(semiIndex + 1)..]))
                {
                    continue;
                }

                if (string.Equals(mediaRange, "*/*", StringComparison.OrdinalIgnoreCase))
                {
                    acceptsJson = true;
                    acceptsSse = true;
                }
                else if (string.Equals(mediaRange, "application/*", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(mediaRange, "application/json", StringComparison.OrdinalIgnoreCase))
                {
                    acceptsJson = true;
                }
                else if (string.Equals(mediaRange, "text/*", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(mediaRange, "text/event-stream", StringComparison.OrdinalIgnoreCase))
                {
                    acceptsSse = true;
                }
            }
        }

        return acceptsJson && acceptsSse;
    }

    private static bool IsZeroQuality(string parameters)
    {
        foreach (var rawParam in parameters.Split(';'))
        {
            var equalsIndex = rawParam.IndexOf('=');
            if (equalsIndex < 0)
            {
                continue;
            }

            var name = rawParam[..equalsIndex].Trim();
            if (!string.Equals(name, "q", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var value = rawParam[(equalsIndex + 1)..].Trim();
            if (double.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var q) && q <= 0.0)
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasJsonContentType(McpHttpHeaders headers)
    {
        if (!headers.TryGetSingleValue("Content-Type", out var contentType) || string.IsNullOrWhiteSpace(contentType))
        {
            return false;
        }

        var semiIndex = contentType.IndexOf(';');
        var mediaType = (semiIndex >= 0 ? contentType[..semiIndex] : contentType).Trim();
        return string.Equals(mediaType, "application/json", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryValidateProtocolVersionHeader(
        McpHttpHeaders headers,
        out string? protocolVersion,
        out string? rejectedVersion)
    {
        protocolVersion = null;
        rejectedVersion = null;

        if (!headers.TryGetValues("MCP-Protocol-Version", out var values))
        {
            return true;
        }

        if (values.Count != 1)
        {
            return false;
        }

        var candidate = values[0].Trim();
        foreach (var supported in SupportedProtocolVersions)
        {
            if (string.Equals(candidate, supported, StringComparison.Ordinal))
            {
                protocolVersion = supported;
                return true;
            }
        }

        rejectedVersion = candidate;
        return false;
    }

    private static ValueTask WriteJsonRpcErrorAsync(
        McpHttpContext context,
        int statusCode,
        McpErrorCode code,
        string message,
        JsonNode? data = null,
        CancellationToken cancellationToken = default)
    {
        var error = new JsonRpcError
        {
            Id = default,
            Error = new JsonRpcErrorDetail
            {
                Code = (int)code,
                Message = message,
                Data = data
            }
        };

        var payload = JsonSerializer.SerializeToUtf8Bytes(
            error,
            McpJsonUtilities.GetTypeInfo<JsonRpcError>(McpJsonUtilities.DefaultOptions));

        return context.Response.WriteBytesAsync(
            statusCode,
            "application/json; charset=utf-8",
            payload,
            cancellationToken);
    }
}
