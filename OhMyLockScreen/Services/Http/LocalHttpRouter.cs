using Microsoft.Extensions.Logging;
using OhMyLockScreen.Models;
using OhMyLockScreen.Shared.Extensions.Http;
using OhMyLockScreen.Shared.Models.Http;

namespace OhMyLockScreen.Services.Http;

internal sealed record ConfiguredHttpRoute(
    LocalHttpRoute Route,
    string? Setting = null,
    Func<Settings, bool>? IsEnabled = null);

internal sealed class LocalHttpRouter
{
    private sealed record Endpoint(LocalHttpRoute Route, CancellationToken Disabled);

    private readonly HttpLoopbackGuard _guard;
    private readonly ConfiguredHttpRoute[] _configured;
    private readonly Dictionary<string, Dictionary<string, Endpoint>> _routes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<ConfiguredHttpRoute, CancellationTokenSource> _active = [];

    public LocalHttpRouter(
        HttpLoopbackGuard guard,
        IEnumerable<ConfiguredHttpRoute> configured,
        IEnumerable<LocalHttpRoute> plugins,
        ILogger<LocalHttpRouter> logger)
    {
        _guard = guard;
        _configured = configured.ToArray();
        var reserved = _configured.Select(entry => entry.Route.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var route in plugins)
        {
            if (reserved.Contains(route.Path))
            {
                logger.LogWarning("已跳过占用内置 HTTP 路径的插件路由 {Path}", route.Path);
                continue;
            }

            if (!TryAdd(route, default))
            {
                logger.LogWarning("已跳过重复的 HTTP 路由 {Method} {Path}", route.Method, route.Path);
            }
        }
    }

    private bool TryAdd(LocalHttpRoute route, CancellationToken disabled)
    {
        if (!_routes.TryGetValue(route.Path, out var methods))
        {
            methods = new(StringComparer.OrdinalIgnoreCase);
            _routes.Add(route.Path, methods);
        }

        return methods.TryAdd(route.Method, new Endpoint(route, disabled));
    }

    public bool HasRoutes
    {
        get
        {
            lock (_routes)
            {
                return _routes.Count != 0;
            }
        }
    }

    public bool DependsOn(string? property) =>
        string.IsNullOrEmpty(property) || _configured.Any(entry => entry.Setting == property);

    public void Update(Settings? settings)
    {
        lock (_routes)
        {
            foreach (var entry in _configured)
            {
                if (settings != null && (entry.IsEnabled?.Invoke(settings) ?? true))
                {
                    if (_active.ContainsKey(entry))
                    {
                        continue;
                    }

                    var source = new CancellationTokenSource();
                    if (TryAdd(entry.Route, source.Token))
                    {
                        _active.Add(entry, source);
                    }
                    else
                    {
                        source.Dispose();
                    }
                }
                else if (_active.Remove(entry, out var lifetime))
                {
                    var methods = _routes[entry.Route.Path];
                    methods.Remove(entry.Route.Method);
                    if (methods.Count == 0)
                    {
                        _routes.Remove(entry.Route.Path);
                    }

                    // 只中止被关闭路由的请求，保留其他路由的连接和队列租约。
                    _ = CancelAsync(lifetime);
                }
            }
        }
    }

    private static async Task CancelAsync(CancellationTokenSource lifetime)
    {
        using (lifetime)
        {
            await lifetime.CancelAsync().ConfigureAwait(false);
        }
    }

    public async Task DispatchAsync(LocalHttpContext context)
    {
        if (!_guard.TryValidate(context))
        {
            return;
        }

        var path = context.Request.Path.TrimEnd('/');
        Endpoint? endpoint;
        lock (_routes)
        {
            if (!_routes.TryGetValue(path, out var methods))
            {
                context.Response.StatusCode = 404;
                context.Response.Headers.ContentLength = 0;
                return;
            }

            if (!methods.TryGetValue(context.Request.Method, out endpoint))
            {
                context.Response.StatusCode = 405;
                context.Response.Headers.Set("Allow", string.Join(", ", methods.Keys));
                context.Response.Headers.ContentLength = 0;
                return;
            }
        }

        await using var registration = endpoint.Disabled.Register(context.Abort);
        context.RequestAborted.ThrowIfCancellationRequested();
        await endpoint.Route.Handler(context).ConfigureAwait(false);
    }
}
