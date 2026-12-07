using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml.Controls;
using OhMyLockScreen.Shared;
using OhMyLockScreen.Shared.Models.UI;
using Windows.ApplicationModel;

namespace OhMyLockScreen.Services;

public sealed class NativeHostLaunchMonitor(ILogger<NativeHostLaunchMonitor> logger)
{
    internal const int ErrorUntrustedMountPointHResult = unchecked((int)0x800701C0);
    internal const string UntrustedMountPointNotice =
        "注意：若使用过“C 盘搬家”或其类似工具移动并重新链接应用数据目录或本体目录，可能会导致此异常，且此情况不受开发者支持。";

    private readonly object _sync = new();
    private Exception? _lastFailure;
    private Task? _startupProbeTask;

    internal Exception? LastFailure
    {
        get
        {
            lock (_sync)
            {
                return _lastFailure;
            }
        }
    }

    internal event EventHandler<Exception>? LaunchFailed;

    internal static bool IsUntrustedMountPoint(Exception? exception)
    {
        if (exception is null)
        {
            return false;
        }

        if (exception.HResult == ErrorUntrustedMountPointHResult)
        {
            return true;
        }

        if (exception is AggregateException aggregate)
        {
            foreach (var inner in aggregate.InnerExceptions)
            {
                if (IsUntrustedMountPoint(inner))
                {
                    return true;
                }
            }

            return false;
        }

        return IsUntrustedMountPoint(exception.InnerException);
    }

    internal static string FormatFailureMessage(Exception exception)
    {
        var reason = string.IsNullOrWhiteSpace(exception.Message)
            ? exception.GetType().Name
            : exception.Message.Trim();
        return $"本机宿主启动失败，部分功能将不可用：{reason}\n{UntrustedMountPointNotice}";
    }

    internal static ToastMessage CreateWarningToast(Exception exception) => new(FormatFailureMessage(exception))
    {
        Severity = InfoBarSeverity.Warning,
        AutoClose = false
    };

    internal static void ReportCurrentFailure(Exception exception) =>
        IAppHost.TryGetService<NativeHostLaunchMonitor>()?.ReportFailure(exception);

    internal void ReportFailure(Exception exception)
    {
        var shouldNotify = false;
        lock (_sync)
        {
            if (_lastFailure is null)
            {
                _lastFailure = exception;
                shouldNotify = true;
            }
        }

        if (shouldNotify)
        {
            LaunchFailed?.Invoke(this, exception);
        }
    }

    internal Task EnsureStartupProbeAsync()
    {
        lock (_sync)
        {
            if (_lastFailure is not null)
            {
                return Task.CompletedTask;
            }

            return _startupProbeTask ??= RunStartupProbeAsync();
        }
    }

    private async Task RunStartupProbeAsync()
    {
        try
        {
            await FullTrustProcessLauncher.LaunchFullTrustProcessForCurrentAppAsync();
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "本机宿主启动自检失败");
            ReportFailure(exception);
        }
    }
}
