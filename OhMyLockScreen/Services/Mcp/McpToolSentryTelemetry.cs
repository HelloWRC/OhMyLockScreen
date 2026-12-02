using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OhMyLockScreen.Models.Mcp;
using Sentry;
using Sentry.Extensibility;

namespace OhMyLockScreen.Services.Mcp;

/// <summary>
/// Instruments MCP <c>tools/call</c> invocations with Sentry metrics, transactions, and breadcrumbs
/// without recording tool arguments, outputs, or client-supplied error messages.
/// </summary>
internal sealed class McpToolSentryTelemetry
{
    internal const string MetricCalls = "mcp.tool.calls";
    internal const string MetricDuration = "mcp.tool.duration";
    internal const string TransactionOperation = "mcp.server";
    internal const string MethodCallTool = "tools/call";
    internal const string BreadcrumbCategory = "mcp.tool";
    internal const string StatusOk = "ok";
    internal const string StatusError = "error";
    internal const string UnknownToolName = "unknown";

    internal const string ErrorTypeToolError = "tool_error";
    internal const string ErrorTypeUnknownTool = "unknown_tool";
    internal const string ErrorTypeProtocolError = "protocol_error";
    internal const string ErrorTypeCancelled = "cancelled";
    internal const string ErrorTypeException = "exception";

    private readonly IServiceProvider _applicationServices;
    private readonly Func<IHub?>? _hubResolver;

    public McpToolSentryTelemetry(McpMainApplicationServices mainServices)
        : this(mainServices.Services, null)
    {
    }

    internal McpToolSentryTelemetry(IServiceProvider applicationServices, Func<IHub?>? hubResolver = null)
    {
        _applicationServices = applicationServices;
        _hubResolver = hubResolver;
    }

    public McpRequestHandler<CallToolRequestParams, CallToolResult> Filter(
        McpRequestHandler<CallToolRequestParams, CallToolResult> next) =>
        (context, cancellationToken) => InvokeAsync(context, next, cancellationToken);

    public async ValueTask<CallToolResult> InvokeAsync(
        RequestContext<CallToolRequestParams> context,
        McpRequestHandler<CallToolRequestParams, CallToolResult> next,
        CancellationToken cancellationToken)
    {
        var hub = ResolveHub();
        if (hub is null)
        {
            return await next(context, cancellationToken).ConfigureAwait(false);
        }

        var startTimestamp = Stopwatch.GetTimestamp();
        var initialToolName = ResolveToolName(context, out _);
        var transaction = StartTransactionSafe(hub, initialToolName);

        try
        {
            var result = await next(context, cancellationToken).ConfigureAwait(false);
            var isError = result.IsError == true;
            RecordOutcomeSafe(
                hub,
                transaction,
                context,
                startTimestamp,
                isSuccess: !isError,
                errorType: isError ? ErrorTypeToolError : null,
                spanStatus: isError ? SpanStatus.InternalError : SpanStatus.Ok);
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            RecordOutcomeSafe(
                hub,
                transaction,
                context,
                startTimestamp,
                isSuccess: false,
                errorType: ErrorTypeCancelled,
                spanStatus: SpanStatus.Cancelled);
            throw;
        }
        catch (McpProtocolException exception)
        {
            _ = ResolveToolName(context, out var isKnownTool);
            var (errorType, spanStatus) = isKnownTool
                ? (ErrorTypeProtocolError, MapProtocolErrorSpanStatus(exception.ErrorCode))
                : (ErrorTypeUnknownTool, SpanStatus.NotFound);
            RecordOutcomeSafe(
                hub,
                transaction,
                context,
                startTimestamp,
                isSuccess: false,
                errorType: errorType,
                spanStatus: spanStatus);
            throw;
        }
        catch
        {
            RecordOutcomeSafe(
                hub,
                transaction,
                context,
                startTimestamp,
                isSuccess: false,
                errorType: ErrorTypeException,
                spanStatus: SpanStatus.InternalError);
            throw;
        }
    }

    private IHub? ResolveHub()
    {
        try
        {
            if (_hubResolver is not null)
            {
                var resolved = _hubResolver();
                return resolved is { IsEnabled: true } ? resolved : null;
            }

            var hub = _applicationServices.GetService<IHub>();
            if (hub is { IsEnabled: true })
            {
                return hub;
            }

            return SentrySdk.IsEnabled ? HubAdapter.Instance : null;
        }
        catch
        {
            return null;
        }
    }

    private static string ResolveToolName(RequestContext<CallToolRequestParams> context, out bool isKnownTool)
    {
        var matchedId = context.MatchedPrimitive?.Id;
        if (!string.IsNullOrWhiteSpace(matchedId))
        {
            isKnownTool = true;
            return matchedId;
        }

        isKnownTool = false;
        return UnknownToolName;
    }

    private static ITransactionTracer? StartTransactionSafe(IHub hub, string initialToolName)
    {
        try
        {
            // Keep the transaction local rather than binding it to the global scope so concurrent MCP calls do not race.
            return hub.StartTransaction($"{MethodCallTool} {initialToolName}", TransactionOperation);
        }
        catch
        {
            return null;
        }
    }

    private static void RecordOutcomeSafe(
        IHub hub,
        ITransactionTracer? transaction,
        RequestContext<CallToolRequestParams> context,
        long startTimestamp,
        bool isSuccess,
        string? errorType,
        SpanStatus spanStatus)
    {
        try
        {
            var elapsedMs = Math.Max(0d, Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds);
            var toolName = ResolveToolName(context, out _);
            var status = isSuccess ? StatusOk : StatusError;

            EmitMetrics(hub, toolName, status, errorType, elapsedMs);
            AddBreadcrumb(hub, toolName, status, errorType, elapsedMs, isSuccess);
            FinishTransaction(transaction, toolName, status, errorType, isSuccess, spanStatus);
        }
        catch
        {
        }
    }

    private static void EmitMetrics(
        IHub hub,
        string toolName,
        string status,
        string? errorType,
        double elapsedMs)
    {
        Span<KeyValuePair<string, object>> buffer =
        [
            new("mcp.tool.name", toolName),
            new("mcp.tool.status", status),
            default
        ];
        var count = 2;
        if (errorType is not null)
        {
            buffer[count++] = new("mcp.tool.error_type", errorType);
        }

        ReadOnlySpan<KeyValuePair<string, object>> attributes = buffer[..count];
        hub.Metrics.EmitCounter(MetricCalls, 1, attributes);
        hub.Metrics.EmitDistribution(MetricDuration, elapsedMs, MeasurementUnit.Duration.Millisecond, attributes);
    }

    private static void AddBreadcrumb(
        IHub hub,
        string toolName,
        string status,
        string? errorType,
        double elapsedMs,
        bool isSuccess)
    {
        var data = new Dictionary<string, string>(errorType is not null ? 4 : 3, StringComparer.Ordinal)
        {
            ["mcp.tool.name"] = toolName,
            ["mcp.tool.status"] = status,
            ["mcp.tool.duration_ms"] = Math.Round(elapsedMs, 2).ToString("0.##", CultureInfo.InvariantCulture)
        };
        if (errorType is not null)
        {
            data["mcp.tool.error_type"] = errorType;
        }

        var message = errorType is null
            ? $"{toolName} succeeded"
            : $"{toolName} failed ({errorType})";
        hub.AddBreadcrumb(
            message,
            category: BreadcrumbCategory,
            type: "default",
            data: data,
            level: isSuccess ? BreadcrumbLevel.Info : BreadcrumbLevel.Warning);
    }

    private static void FinishTransaction(
        ITransactionTracer? transaction,
        string toolName,
        string status,
        string? errorType,
        bool isSuccess,
        SpanStatus spanStatus)
    {
        if (transaction is null)
        {
            return;
        }

        var expectedName = $"{MethodCallTool} {toolName}";
        if (!string.Equals(transaction.Name, expectedName, StringComparison.Ordinal))
        {
            transaction.Name = expectedName;
        }

        transaction.SetTag("mcp.tool.name", toolName);
        transaction.SetTag("mcp.tool.status", status);
        if (errorType is not null)
        {
            transaction.SetTag("mcp.tool.error_type", errorType);
        }

        transaction.SetData("mcp.method.name", MethodCallTool);
        transaction.SetData("mcp.tool.name", toolName);
        transaction.SetData("mcp.tool.result.is_error", !isSuccess);
        transaction.SetData("mcp.transport", "http");
        if (errorType is not null)
        {
            transaction.SetData("mcp.tool.error_type", errorType);
        }

        transaction.Finish(spanStatus);
    }

    private static SpanStatus MapProtocolErrorSpanStatus(McpErrorCode errorCode) => errorCode switch
    {
        McpErrorCode.InvalidParams => SpanStatus.InvalidArgument,
        McpErrorCode.MethodNotFound => SpanStatus.NotFound,
        _ => SpanStatus.InternalError
    };
}
