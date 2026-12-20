using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Sentry;
using Windows.ApplicationModel;

namespace OhMyLockScreen.Services;

/// <summary>生成应用诊断信息文本并构造问题反馈链接。</summary>
public sealed class DiagnosticService(SettingsService settingsService)
{
    public const string BugReportTemplateBaseUrl =
        "https://github.com/HelloWRC/OhMyLockScreen/issues/new?template=BugReport.yml";

    public static Uri FeatureRequestUri { get; } =
        new("https://github.com/HelloWRC/OhMyLockScreen/issues/new?template=FeatureRequest.yml");

    public static Uri DiscussionsUri { get; } =
        new("https://github.com/HelloWRC/OhMyLockScreen/discussions");

    public static long StartupDurationMs { get; internal set; } = -1;

    public string GetDiagnosticInfo()
    {
        var settings = settingsService.Settings;
        var sentryUid = ResolveSentryUid(settings.SentryUid);
        var memoryBytes = GetCurrentMemoryUsageBytes();

        var items = new Dictionary<string, string>
        {
            ["AppVersion"] = App.AppVersionLong,
            ["AppPackageVersion"] = GetPackageVersion(),
            ["AppProcessArch"] = RuntimeInformation.ProcessArchitecture.ToString(),
            ["SystemOsVersion"] = RuntimeInformation.OSDescription,
            ["SystemOsArch"] = RuntimeInformation.OSArchitecture.ToString(),
            ["RuntimeFramework"] = RuntimeInformation.FrameworkDescription,
            ["SentryUid"] = sentryUid,
            ["SentryTelemetryEnabled"] = settings.EnableSentryTelemetry.ToString(),
            ["SentrySdkEnabled"] = SentrySdk.IsEnabled.ToString(),
            ["CompatibilityUnlockMode"] = settings.CompatibilityUnlockMode.ToString(),
            ["McpServerEnabled"] = settings.EnableMcpServer.ToString(),
            ["AppCurrentMemoryUsage"] = $"{FormatByteSize(memoryBytes)} ({memoryBytes} Bytes)",
            ["AppStartupDurationMs"] = StartupDurationMs.ToString(CultureInfo.InvariantCulture)
        };

        return string.Join(Environment.NewLine, items.Select(pair => $"{pair.Key}: {pair.Value}"));
    }

    public Uri BuildBugReportUri(string? stacktrace = null)
    {
        var diagnostics = GetDiagnosticInfo();
        return BuildBugReportUri(stacktrace, diagnostics);
    }

    internal static Uri BuildBugReportUri(string? stacktrace, string? diagnostics, string? nativeStack = null)
    {
        var builder = new StringBuilder(BugReportTemplateBaseUrl);
        if (!string.IsNullOrWhiteSpace(diagnostics))
        {
            builder.Append("&diagnostics=");
            builder.Append(Uri.EscapeDataString(diagnostics));
        }

        if (!string.IsNullOrWhiteSpace(stacktrace))
        {
            const int maxUriLength = 7500;
            const string prefix = "&stacktrace=";
            var remainingBudget = maxUriLength - builder.Length - prefix.Length;
            if (remainingBudget > 0)
            {
                var encodedStacktrace = EscapeStacktrace(stacktrace, nativeStack, remainingBudget);
                if (encodedStacktrace.Length > 0)
                {
                    builder.Append(prefix);
                    builder.Append(encodedStacktrace);
                }
            }
        }

        return new Uri(builder.ToString());
    }

    public string FormatExceptionDetails(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return FormatExceptionDetails(exception, GetDiagnosticInfo());
    }

    internal static string FormatExceptionDetails(Exception exception, string? diagnostics, string? nativeStack = null)
    {
        ArgumentNullException.ThrowIfNull(exception);
        var stacktrace = exception.ToString();
        if (!string.IsNullOrEmpty(nativeStack))
            stacktrace += Environment.NewLine + Environment.NewLine + nativeStack;
        return string.IsNullOrWhiteSpace(diagnostics)
            ? stacktrace
            : $"{stacktrace}{Environment.NewLine}{Environment.NewLine}{diagnostics}";
    }

    private static string EscapeStacktrace(string exception, string? nativeStack, int budget)
    {
        if (string.IsNullOrEmpty(nativeStack))
            return EscapeWithLengthLimit(exception, budget);

        // Keep the top native frames even if the exception message alone exceeds the URL limit.
        var separator = Uri.EscapeDataString(Environment.NewLine + Environment.NewLine);
        var reserved = Math.Min(budget / 2, separator.Length + Uri.EscapeDataString(nativeStack).Length);
        var encodedException = EscapeWithLengthLimit(exception, budget - reserved);
        var encodedNative = EscapeWithLengthLimit(nativeStack, budget - encodedException.Length - separator.Length);
        return encodedNative.Length == 0 ? encodedException : encodedException + separator + encodedNative;
    }

    private static string EscapeWithLengthLimit(string value, int maxEncodedLength)
    {
        const string truncationNotice = "\n...(truncated)";
        var escaped = Uri.EscapeDataString(value);
        if (escaped.Length <= maxEncodedLength)
        {
            return escaped;
        }

        var escapedNotice = Uri.EscapeDataString(truncationNotice);
        if (escapedNotice.Length >= maxEncodedLength)
        {
            return string.Empty;
        }

        var contentBudget = maxEncodedLength - escapedNotice.Length;
        var low = 0;
        var high = value.Length;
        while (low < high)
        {
            var mid = (low + high + 1) / 2;
            var candidateLength = Uri.EscapeDataString(value[..mid]).Length;
            if (candidateLength <= contentBudget)
            {
                low = mid;
            }
            else
            {
                high = mid - 1;
            }
        }

        // Avoid splitting a UTF-16 surrogate pair at the truncation boundary.
        if (low > 0 && char.IsHighSurrogate(value[low - 1]))
        {
            low--;
        }

        return low == 0
            ? string.Empty
            : Uri.EscapeDataString(value[..low]) + escapedNotice;
    }

    private static string ResolveSentryUid(string? configuredUid)
    {
        if (App.TryNormalizeSentryUid(configuredUid, out var normalized))
        {
            return normalized;
        }

        if (App.TryNormalizeSentryUid(App.CurrentSentryUid, out normalized))
        {
            return normalized;
        }

        return "none";
    }

    private static string GetPackageVersion()
    {
        try
        {
            var version = Package.Current.Id.Version;
            return $"{version.Major}.{version.Minor}.{version.Build}.{version.Revision}";
        }
        catch
        {
            return "Unknown";
        }
    }

    private static long GetCurrentMemoryUsageBytes()
    {
        try
        {
            using var process = Process.GetCurrentProcess();
            return Math.Max(0L, process.WorkingSet64);
        }
        catch
        {
            return 0L;
        }
    }

    internal static string FormatByteSize(long bytes)
    {
        if (bytes < 0)
        {
            bytes = 0;
        }

        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double size = bytes;
        var unitIndex = 0;
        while (size >= 1024d && unitIndex < units.Length - 1)
        {
            size /= 1024d;
            unitIndex++;
        }

        return unitIndex == 0
            ? $"{bytes} B"
            : $"{size.ToString("0.##", CultureInfo.InvariantCulture)} {units[unitIndex]}";
    }
}
