using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OhMyLockScreen.Models;
using OhMyLockScreen.Services.Diagnostics;
using OhMyLockScreen.Core.Services.Logging;
using Sentry;
using Sentry.Extensions.Hosting;
using Sentry.Extensions.Logging;
using Sentry.Protocol;
using Windows.Storage;

namespace OhMyLockScreen;

public sealed partial class App
{
    private const string DefaultSentryDsn =
        "https://4bae633e9cc8f3eb2ed795d7d8e728fb@o4512527194783744.ingest.us.sentry.io/4512527264710656";
    private const string UnhandledExceptionMechanism = "Application.UnhandledException";
    private const string UnhandledExceptionMarkerKey = "OhMyLockScreen.Sentry.UnhandledException";
    internal const string SentryLifetimeTagKey = "lifetime";
    internal const string SentryEditorLifetime = "editor";
    internal const string SentryLockScreenLifetime = "lockscreen";
    private static volatile string? _currentSentryLifetime;
    private static volatile string? _sentryUid;

    internal static string? SentryDsnOverride { get; set; }

    internal static string? CurrentSentryLifetime
    {
        get => _currentSentryLifetime;
        set => _currentSentryLifetime = value;
    }

    internal static string? CurrentSentryUid
    {
        get => _sentryUid;
        set => _sentryUid = value;
    }

    internal static void UpdateSentryLifetimeTag(bool isLockScreen)
    {
        var lifetime = isLockScreen ? SentryLockScreenLifetime : SentryEditorLifetime;
        _currentSentryLifetime = lifetime;
        if (SentrySdk.IsEnabled)
        {
            SentrySdk.ConfigureScope(scope => scope.SetTag(SentryLifetimeTagKey, lifetime));
        }
    }

    internal static string ResolveSentryDsn()
    {
        if (SentryDsnOverride is not null)
        {
            return SentryDsnOverride;
        }

        var envDsn = Environment.GetEnvironmentVariable("SENTRY_DSN");
        return !string.IsNullOrWhiteSpace(envDsn) ? envDsn : DefaultSentryDsn;
    }

    internal static string ResolveSentryEnvironment()
    {
        var envName = Environment.GetEnvironmentVariable("SENTRY_ENVIRONMENT");
        if (!string.IsNullOrWhiteSpace(envName))
        {
            return envName;
        }

#if DEBUG
        return "development";
#else
        return "production";
#endif
    }

    internal static string ResolveSentryRelease()
    {
        var envRelease = Environment.GetEnvironmentVariable("SENTRY_RELEASE");
        if (!string.IsNullOrWhiteSpace(envRelease))
        {
            return envRelease;
        }

        if (!string.IsNullOrWhiteSpace(AppGitHash) &&
            !string.Equals(AppGitHash, "Unknown", StringComparison.OrdinalIgnoreCase))
        {
            return $"ohmylockscreen@{AppVersion}+{AppGitHash[..Math.Min(7, AppGitHash.Length)]}";
        }

        return $"ohmylockscreen@{AppVersion}";
    }

    internal static bool ReadPersistedSentryTelemetryEnabled(string settingsPath)
    {
        if (TryReadSentryTelemetryEnabledFromFile(settingsPath, out var enabled))
        {
            return enabled;
        }

        if (TryReadSentryTelemetryEnabledFromFile(settingsPath + ".bak", out enabled))
        {
            return enabled;
        }

        return true;
    }

    private static bool TryReadSentryTelemetryEnabledFromFile(string path, out bool enabled)
    {
        enabled = true;
        try
        {
            if (!File.Exists(path))
            {
                return false;
            }

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var document = JsonDocument.Parse(stream);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            if (document.RootElement.TryGetProperty(nameof(Settings.EnableSentryTelemetry), out var property))
            {
                if (property.ValueKind == JsonValueKind.False)
                {
                    enabled = false;
                    return true;
                }

                if (property.ValueKind == JsonValueKind.True)
                {
                    enabled = true;
                    return true;
                }
            }

            enabled = true;
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
    }

    internal static bool TryNormalizeSentryUid(string? raw, out string normalized)
    {
        if (Guid.TryParse(raw, out var parsed) && parsed != Guid.Empty)
        {
            normalized = parsed.ToString("D");
            return true;
        }

        normalized = string.Empty;
        return false;
    }

    internal static string? ReadPersistedSentryUid(string settingsPath)
    {
        if (TryReadSentryUidFromFile(settingsPath, out var uid))
        {
            return uid;
        }

        if (TryReadSentryUidFromFile(settingsPath + ".bak", out uid))
        {
            return uid;
        }

        return null;
    }

    private static bool TryReadSentryUidFromFile(string path, out string uid)
    {
        uid = string.Empty;
        try
        {
            if (!File.Exists(path))
            {
                return false;
            }

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var document = JsonDocument.Parse(stream);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            if (document.RootElement.TryGetProperty(nameof(Settings.SentryUid), out var property) &&
                property.ValueKind == JsonValueKind.String &&
                TryNormalizeSentryUid(property.GetString(), out var normalized))
            {
                uid = normalized;
                return true;
            }

            return false;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
    }

    internal static string EnsureSentryUid(string settingsPath)
    {
        if (TryNormalizeSentryUid(_sentryUid, out var existing))
        {
            _sentryUid = existing;
            return existing;
        }

        var resolved = ReadPersistedSentryUid(settingsPath) ?? Guid.NewGuid().ToString("D");
        _sentryUid = resolved;
        return resolved;
    }

    internal static string SyncSentryUidWithSettings(Services.SettingsService settingsService)
    {
        ArgumentNullException.ThrowIfNull(settingsService);
        string resolved;
        if (TryNormalizeSentryUid(settingsService.Settings.SentryUid, out var persisted))
        {
            resolved = persisted;
            if (!string.Equals(settingsService.Settings.SentryUid, persisted, StringComparison.Ordinal))
            {
                settingsService.Settings.SentryUid = persisted;
            }
        }
        else
        {
            resolved = TryNormalizeSentryUid(_sentryUid, out var current)
                ? current
                : Guid.NewGuid().ToString("D");
            settingsService.Settings.SentryUid = resolved;
        }

        _sentryUid = resolved;
        if (SentrySdk.IsEnabled)
        {
            SentrySdk.ConfigureScope(scope => scope.User = new SentryUser { Id = resolved });
        }

        return resolved;
    }

    private static void ConfigureSentryHost(IHostBuilder builder, string settingsPath)
    {
        EnsureSentryUid(settingsPath);
        if (!ReadPersistedSentryTelemetryEnabled(settingsPath))
        {
            return;
        }

        var dsn = ResolveSentryDsn();
        if (string.IsNullOrWhiteSpace(dsn))
        {
            return;
        }

        builder.UseSentry(options => ConfigureSentry(options, dsn));
    }

    internal static void ConfigureSentry(SentryGenericHostOptions options, string dsn)
    {
        options.Dsn = dsn;
        options.SendDefaultPii = false;
        options.IsGlobalModeEnabled = true;
        options.AutoSessionTracking = true;
        options.EnableLogs = true;
        options.AttachStacktrace = true;
        options.MinimumBreadcrumbLevel = LogLevel.Information;
        options.MinimumEventLevel = LogLevel.Error;
        // Avoid delaying lock-screen activation by flushing cached offline payloads synchronously at startup.
        options.InitCacheFlushTimeout = TimeSpan.Zero;
        options.Environment = ResolveSentryEnvironment();
        options.Release = ResolveSentryRelease();
#if DEBUG
        options.TracesSampleRate = 1.0;
#else
        options.TracesSampleRate = 0.1;
#endif

        var localFolder = ApplicationData.Current.LocalFolder.Path;
        if (!string.IsNullOrWhiteSpace(localFolder) && Directory.Exists(localFolder))
        {
            options.CacheDirectoryPath = Path.Combine(localFolder, "SentryCache");
        }

        options.AddLogEntryFilter(ShouldFilterSentryLogEntry);
        options.SetBeforeSend(static (sentryEvent, hint) => ScrubSentryEvent(sentryEvent, hint));
        options.SetBeforeBreadcrumb(static (breadcrumb, _) => ScrubSentryBreadcrumb(breadcrumb));
        options.SetBeforeSendLog(static log => ContainsPrivateLogData(log) ? null : log);
        var initialLifetime = _currentSentryLifetime;
        var initialUid = _sentryUid;
        if (initialLifetime is not null || !string.IsNullOrWhiteSpace(initialUid))
        {
            options.ConfigureScope(scope =>
            {
                if (initialLifetime is not null)
                {
                    scope.SetTag(SentryLifetimeTagKey, initialLifetime);
                }

                if (!string.IsNullOrWhiteSpace(initialUid))
                {
                    scope.User = new SentryUser { Id = initialUid };
                }
            });
        }
    }

    [GeneratedRegex(@"[A-Z]:[\\/]+(?:Users|WpSystem)[\\/]+[^\\/:*?""<>|\r\n]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ProfileDirectory();

    private static bool ContainsPrivateText(string? value) =>
        !string.IsNullOrEmpty(value) && (FileLoggerProvider.ContainsCoordinates(value) || ProfileDirectory().IsMatch(value));

    private static string ScrubText(string value) => string.IsNullOrEmpty(value)
        ? value
        : ProfileDirectory().Replace(FileLoggerProvider.RedactCoordinates(value), "%USERPROFILE%");

    private static bool ContainsPrivateLogData(SentryLog log)
    {
        // 结构化日志会在格式化消息之外再次传输原始参数。
        return log.TryGetAttribute("category.name", out var category) && IsMcpSdkCategory(category as string)
            || ContainsPrivateText(log.Message) || ContainsPrivateText(log.Template)
            || !log.Parameters.IsDefaultOrEmpty && log.Parameters.Any(pair => ContainsPrivateText(pair.Value as string))
            || log.TryGetAttribute("exception.message", out var message) && ContainsPrivateText(message as string)
            || log.TryGetAttribute("exception.stacktrace", out var stack) && ContainsPrivateText(stack as string);
    }

    internal static SentryEvent ScrubSentryEvent(SentryEvent sentryEvent, SentryHint? hint = null)
    {
        if (_currentSentryLifetime is { } lifetime && !sentryEvent.Tags.ContainsKey(SentryLifetimeTagKey))
        {
            sentryEvent.SetTag(SentryLifetimeTagKey, lifetime);
        }

        if (_sentryUid is { } sentryUid && string.IsNullOrWhiteSpace(sentryEvent.User.Id))
        {
            sentryEvent.User.Id = sentryUid;
        }

        foreach (var (key, value) in sentryEvent.Tags.Where(item => ContainsPrivateText(item.Value)).ToArray())
        {
            sentryEvent.SetTag(key, ScrubText(value));
        }

        foreach (var (key, value) in sentryEvent.Extra.ToArray())
        {
            if (value is string text && ContainsPrivateText(text)) sentryEvent.SetExtra(key, ScrubText(text));
        }

        if (sentryEvent.Message is { } message)
        {
            if (message.Formatted != null) message.Formatted = ScrubText(message.Formatted);
            if (message.Message != null) message.Message = ScrubText(message.Message);
            message.Params = message.Params?.Select(value => value is string text ? ScrubText(text) : value).ToArray();
        }

        if (sentryEvent.SentryExceptions is { } exceptions)
        {
            foreach (var exception in exceptions)
            {
                if (exception.Mechanism?.Data is { } data)
                {
                    data.Remove(SentryNativeStack.RestrictedReferenceKey);
                    foreach (var (key, value) in data.ToArray())
                    {
                        if (value is string text) data[key] = ScrubText(text);
                    }
                }

                if (exception.Value != null) exception.Value = ScrubText(exception.Value);
                if (exception.Stacktrace?.Frames is not { } frames) continue;
                foreach (var frame in frames)
                {
                    if (frame.FileName != null) frame.FileName = ScrubText(frame.FileName);
                    if (frame.AbsolutePath != null) frame.AbsolutePath = ScrubText(frame.AbsolutePath);
                }
            }
        }

        if (IsMarkedUnhandledException(sentryEvent.Exception) &&
            sentryEvent.SentryExceptions is { } unhandledExceptions)
        {
            foreach (var sentryException in unhandledExceptions)
            {
                sentryException.Mechanism ??= new Mechanism();
                sentryException.Mechanism.Type = UnhandledExceptionMechanism;
                sentryException.Mechanism.Handled = false;
            }

            if (hint != null)
                SentryNativeStack.Attach(sentryEvent, hint);
        }

        return sentryEvent;
    }

    internal static Breadcrumb ScrubSentryBreadcrumb(Breadcrumb breadcrumb)
    {
        var redactData = breadcrumb.Data?.Values.Any(ContainsPrivateText) == true;
        if (!ContainsPrivateText(breadcrumb.Message) && !redactData)
        {
            return breadcrumb;
        }

        var data = redactData
            ? breadcrumb.Data!.ToDictionary(pair => pair.Key, pair => ScrubText(pair.Value), StringComparer.Ordinal)
            : breadcrumb.Data;
        return new Breadcrumb(
            ScrubText(breadcrumb.Message ?? string.Empty),
            breadcrumb.Type ?? string.Empty,
            data,
            breadcrumb.Category,
            breadcrumb.Level);
    }

    // SDK 日志含客户端原始工具名及工具抛出的异常。调用结果由 McpToolSentryTelemetry 单独上报。
    private static bool IsMcpSdkCategory(string? category) =>
        category?.StartsWith("ModelContextProtocol.", StringComparison.Ordinal) == true;

    internal static bool ShouldFilterSentryLogEntry(
        string? category,
        LogLevel level,
        EventId eventId,
        Exception? exception) => IsMcpSdkCategory(category) || IsMarkedUnhandledException(exception);

    internal static bool IsMarkedUnhandledException(Exception? exception) =>
        exception is not null &&
        exception.Data.Contains(UnhandledExceptionMarkerKey) &&
        exception.Data[UnhandledExceptionMarkerKey] is true;

    internal static void MarkUnhandledExceptionForSentry(Exception exception)
    {
        exception.SetSentryMechanism(UnhandledExceptionMechanism, handled: false);
        if (!exception.Data.IsReadOnly)
        {
            exception.Data[UnhandledExceptionMarkerKey] = true;
        }
    }

    private static void CaptureUnhandledExceptionForSentry(Exception exception, SentryNativeStack? nativeStack)
    {
        if (SentrySdk.IsEnabled)
        {
            if (nativeStack == null)
                SentrySdk.CaptureException(exception);
            else
                SentrySdk.CaptureEvent(new SentryEvent(exception), scope: null, hint: nativeStack.CreateHint());
        }
    }
}
