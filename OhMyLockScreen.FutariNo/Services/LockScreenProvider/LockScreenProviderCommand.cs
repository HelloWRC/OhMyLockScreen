using OhMyLockScreen.Core.Models.LockScreenProvider;
using OhMyLockScreen.FutariNo.Models;

namespace OhMyLockScreen.FutariNo.Services.LockScreenProvider;

internal static class LockScreenProviderCommand
{
    internal static LockScreenProviderResponse Execute(
        LockScreenProviderRequest request,
        string appUserModelId,
        LockScreenRegistryAccess registry,
        bool supportsExcludedKey,
        Func<string?> checkEnvironment,
        Func<string, ShellExperienceRecoveryResult> recover,
        Func<bool> restartExplorer)
    {
        if (!supportsExcludedKey && request.Operation is LockScreenProviderOperation.Enable or LockScreenProviderOperation.Disable)
        {
            return new(request.RequestId, false, false, null, "请使用 LockScreenSwitcher 切换锁屏应用。");
        }

        if (request.Operation == LockScreenProviderOperation.RestartExplorer)
        {
            var restarted = restartExplorer();
            return new(request.RequestId, restarted, false, null, restarted ? null : "无法重启 Windows 资源管理器。");
        }

        var state = registry.Read(appUserModelId);
        var warning = GetEnableWarning(checkEnvironment);
        var needsRestart = false;
        switch (request.Operation)
        {
            case LockScreenProviderOperation.Query:
                break;
            case LockScreenProviderOperation.Enable when warning != null:
                return new(request.RequestId, false, state.IsEnabled, state.Value, warning) { EnableWarning = warning };
            case LockScreenProviderOperation.Enable:
            case LockScreenProviderOperation.Disable:
                var enable = request.Operation == LockScreenProviderOperation.Enable;
                if (!enable && !state.IsEnabled)
                {
                    break;
                }

                state = registry.SetEnabled(appUserModelId, enable);
                var result = recover(appUserModelId);
                // An unregistered target needs no cleanup when switching providers.
                needsRestart = !result.Succeeded && (result.HResult != 0 || result.WasRegistered);
                break;
            default:
                throw new InvalidOperationException("未知的锁屏提供程序操作。");
        }

        return new(request.RequestId, true, state.IsEnabled, state.Value, null)
        {
            EnableWarning = warning,
            NeedsExplorerRestart = needsRestart
        };
    }

    private static string? GetEnableWarning(Func<string?> checkEnvironment)
    {
        try
        {
            return checkEnvironment();
        }
        catch (Exception)
        {
            return "无法检查当前系统环境是否支持设置第三方锁屏，请稍后重试。";
        }
    }
}
