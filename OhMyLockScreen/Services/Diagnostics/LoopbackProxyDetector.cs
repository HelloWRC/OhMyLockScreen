using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Reactive;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using Windows.Networking.Connectivity;

namespace OhMyLockScreen.Services.Diagnostics;

internal sealed class LoopbackProxyDetector(HttpClient client) : IDisposable
{
    private static readonly Uri Microsoft = new("https://www.microsoft.com/");
    private static readonly Uri Weather = new("https://weatherapi.market.xiaomi.com/");
    private readonly Subject<Unit> _stopping = new();

    internal IDisposable Watch(Action warn)
    {
        var changes = Observable.Create<Unit>(observer =>
        {
            void Changed(object sender) => observer.OnNext(Unit.Default);
            NetworkInformation.NetworkStatusChanged += Changed;
            return Disposable.Create(() => NetworkInformation.NetworkStatusChanged -= Changed);
        });

        var checks = changes.StartWith(Unit.Default)
            .Select(_ => Observable.FromAsync(CheckAfterNetworkChangeAsync));
        return Observable.Switch(checks)
            .Where(blocked => blocked)
            .Take(1)
            .TakeUntil(_stopping)
            .Subscribe(_ => warn(), error => Debug.WriteLine(error));
    }

    private async Task<bool> CheckAfterNetworkChangeAsync(CancellationToken cancellationToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
        return await CheckAsync(cancellationToken).ConfigureAwait(false);
    }

    internal async Task<bool> CheckAsync(CancellationToken cancellationToken)
    {
        try
        {
            // PAC 规则可能为不同站点指定不同的代理。
            using var lookup = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            lookup.CancelAfter(TimeSpan.FromSeconds(5));
            if (!await UsesLoopbackAsync(Microsoft, lookup.Token).ConfigureAwait(false) &&
                !await UsesLoopbackAsync(Weather, lookup.Token).ConfigureAwait(false))
            {
                return false;
            }

            return !await CanReachAsync(Microsoft, cancellationToken).ConfigureAwait(false) &&
                   !await CanReachAsync(Weather, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            Debug.WriteLine($"无法完成回环代理检测：{error.GetType().Name}");
            return false;
        }
    }

    private static async Task<bool> UsesLoopbackAsync(Uri target, CancellationToken cancellationToken)
    {
        var configuration = await NetworkInformation.GetProxyConfigurationAsync(target)
            .AsTask(cancellationToken).ConfigureAwait(false);
        return configuration.ProxyUris.Any(proxy => proxy.IsLoopback ||
            IPAddress.TryParse(proxy.IdnHost, out var address) && IPAddress.IsLoopback(address));
    }

    private async Task<bool> CanReachAsync(Uri target, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, target);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            // 收到站点的 HTTP 错误响应（例如不支持 HEAD）也能证明连接成功。
            return response.StatusCode != HttpStatusCode.ProxyAuthenticationRequired;
        }
        catch (HttpRequestException)
        {
            return false;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    public void Dispose()
    {
        _stopping.OnNext(Unit.Default);
        _stopping.Dispose();
        client.Dispose();
    }
}
