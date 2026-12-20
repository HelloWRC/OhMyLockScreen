using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;
using Windows.UI.Core;

namespace OhMyLockScreen.Helpers.UI;

internal static class WebView2Initialization
{
    private const string BackgroundVariable = "WEBVIEW2_DEFAULT_BACKGROUND_COLOR";
    private static readonly SemaphoreSlim Initialization = new(1, 1);

    public static async Task EnsureAsync(
        WebView2 view, bool transparent = false, CancellationToken cancellationToken = default)
    {
        var dispatcher = view.Dispatcher;
        // WinUI 2 只在创建控制器时从进程环境读取底色。跨视图协调初始化，避免网页组件继承说明页的透明设置。
        await Initialization.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var previous = transparent ? Environment.GetEnvironmentVariable(BackgroundVariable) : null;
            try
            {
                IAsyncAction? initialization = null;
                void Start()
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (transparent) Environment.SetEnvironmentVariable(BackgroundVariable, "00FFFFFF");
                    initialization = view.EnsureCoreWebView2Async();
                }

                if (dispatcher.HasThreadAccess)
                {
                    Start();
                }
                else if (!await dispatcher.TryRunAsync(CoreDispatcherPriority.Normal, Start))
                {
                    throw new OperationCanceledException("网页所在窗口已关闭。");
                }
                await initialization!;
            }
            finally
            {
                if (transparent) Environment.SetEnvironmentVariable(BackgroundVariable, previous);
            }
        }
        finally
        {
            Initialization.Release();
        }
    }
}
