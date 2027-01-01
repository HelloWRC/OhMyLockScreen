using System.Diagnostics;
using System.Reactive.Disposables;
using Windows.ApplicationModel;

namespace OhMyLockScreen.Shared.Helpers;

internal static class SuspensionHelper
{
    // 系统可能已结束挂起操作。即使拿不到延迟，仍需尽力保存设置并暂停播放。
    internal static IDisposable? TryDefer(SuspendingEventArgs? args)
    {
        try
        {
            var deferral = args?.SuspendingOperation?.GetDeferral();
            return deferral == null ? null : Disposable.Create(() =>
            {
                try
                {
                    deferral.Complete();
                }
                catch (Exception exception)
                {
                    Debug.WriteLine($"无法完成挂起延迟：{exception}");
                }
            });
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"无法获取挂起延迟：{exception}");
            return null;
        }
    }
}
