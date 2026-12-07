using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using Windows.UI.Core;

namespace OhMyLockScreen.Shared.Helpers.UI;

/// <summary>安全写入系统剪贴板，针对外部剪贴板监听引起的 OpenClipboard 锁竞争（0x800401D0）自动退避重试。</summary>
public static class ClipboardHelper
{
    public const int ClipbrdECantOpenHResult = unchecked((int)0x800401D0);

    private static readonly int[] DefaultRetryDelaysMs = [20, 40, 60, 100, 150];

    public static Task CopyTextAsync(CoreDispatcher dispatcher, string text) =>
        CopyTextAsync(dispatcher, text, DefaultRetryDelaysMs);

    internal static async Task CopyTextAsync(CoreDispatcher dispatcher, string text, int[] retryDelaysMs)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(text);

        await ExecuteWithClipboardRetryAsync(
            dispatcher,
            () =>
            {
                var package = new DataPackage();
                package.SetText(text);
                Clipboard.SetContent(package);
            },
            retryDelaysMs,
            suppressCantOpenAfterRetries: false);

        // SetContent 会立即触发 WM_CLIPBOARDUPDATE 唤醒系统剪贴板历史等监听进程；
        // 紧随其后的 Flush 偶发 OpenClipboard 竞争，退避重试并在内容已写入时避免误报失败。
        await ExecuteWithClipboardRetryAsync(
            dispatcher,
            Clipboard.Flush,
            retryDelaysMs,
            suppressCantOpenAfterRetries: true);
    }

    private static async Task ExecuteWithClipboardRetryAsync(
        CoreDispatcher dispatcher,
        Action action,
        int[] retryDelaysMs,
        bool suppressCantOpenAfterRetries)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await RunOnDispatcherAsync(dispatcher, action);
                return;
            }
            catch (COMException exception) when (exception.HResult == ClipbrdECantOpenHResult)
            {
                if (attempt >= retryDelaysMs.Length)
                {
                    if (suppressCantOpenAfterRetries)
                    {
                        return;
                    }

                    throw;
                }

                await Task.Delay(retryDelaysMs[attempt]);
            }
        }
    }

    private static Task RunOnDispatcherAsync(CoreDispatcher dispatcher, Action action)
    {
        if (dispatcher.HasThreadAccess)
        {
            action();
            return Task.CompletedTask;
        }

        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
        {
            try
            {
                action();
                completion.TrySetResult();
            }
            catch (Exception exception)
            {
                completion.TrySetException(exception);
            }
        });
        return completion.Task;
    }
}
