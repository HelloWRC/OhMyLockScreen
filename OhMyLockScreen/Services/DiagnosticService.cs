using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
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

    public Uri BuildBugReportUri()
    {
        var diagnostics = GetDiagnosticInfo();
        return new Uri($"{BugReportTemplateBaseUrl}&diagnostics={Uri.EscapeDataString(diagnostics)}");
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
