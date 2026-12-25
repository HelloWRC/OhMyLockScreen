using Microsoft.Extensions.Logging;
using OhMyLockScreen.Core;
using OhMyLockScreen.Core.Abstractions.Services.Rpc;
using OhMyLockScreen.Core.Models.Rpc;
using OhMyLockScreen.Core.Services.Rpc;
using OhMyLockScreen.Shared.Helpers.UI;
using Windows.Storage;
using Windows.UI.Core;
using Windows.UI.Xaml;

namespace OhMyLockScreen.Hosting;

internal static class DesktopRestart
{
    private static string Ticket => Path.Combine(ApplicationData.Current.LocalFolder.Path, "DesktopRestart.txt");

    internal static async Task PrepareAsync(CancellationToken token)
    {
        var broker = IAppHost.GetRequiredService<IDesktopHostRpc>();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var id = await broker.PrepareDesktopRestartAsync(timeout.Token).ConfigureAwait(false);
        if (id.HasValue) File.WriteAllText(Ticket, id.Value.ToString("N"));
        else File.Delete(Ticket);

        // 旧服务端仍可能持有已授权插件。先让它释放会话，再由 UWP 请求系统重启。
        var connection = IAppHost.GetRequiredService<RpcConnection>();
        await connection.DisconnectForRestartAsync(timeout.Token).ConfigureAwait(false);
        var path = Path.Combine(ApplicationData.Current.LocalFolder.Path, FutariNoStartup.DirectoryName, FutariNoStartup.HostLease);
        while (true)
        {
            timeout.Token.ThrowIfCancellationRequested();
            try
            {
                using var lease = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
                return;
            }
            catch (IOException error) when ((error.HResult & 0xffff) is 32 or 33)
            {
                await Task.Delay(100, timeout.Token).ConfigureAwait(false);
            }
        }
    }

    internal static async Task RestoreAsync(Window window)
    {
        var dispatcher = window.Dispatcher;
        try
        {
            if (!File.Exists(Ticket)) return;
            var date = File.GetLastWriteTimeUtc(Ticket);
            var value = File.ReadAllText(Ticket);
            File.Delete(Ticket);
            if (DateTime.UtcNow - date > TimeSpan.FromMinutes(2) ||
                !Guid.TryParseExact(value, "N", out var id) || id == Guid.Empty) return;

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35));
            var error = await IAppHost.GetRequiredService<IDesktopHostRpc>()
                .OpenDesktopAsync(id, timeout.Token).ConfigureAwait(false);
            if (error != null) throw new InvalidOperationException(error);
        }
        catch (Exception error)
        {
            IAppHost.TryGetService<ILogger<App>>()?.LogWarning(error, "恢复桌面预览失败");
            try
            {
                await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                {
                    if (window.Content is FrameworkElement root)
                        root.ShowErrorToast("无法恢复桌面预览", error);
                });
            }
            catch (Exception closed) { System.Diagnostics.Debug.WriteLine(closed); }
        }
    }
}
