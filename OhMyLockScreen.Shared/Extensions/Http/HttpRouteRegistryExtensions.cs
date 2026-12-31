using System.Net.Http;
using Microsoft.Extensions.DependencyInjection;
using OhMyLockScreen.Core.Models.Http;
using OhMyLockScreen.Shared.Models.Http;

namespace OhMyLockScreen.Shared.Extensions.Http;

public sealed class LocalHttpRoute
{
    public LocalHttpRoute(string method, string path, Func<LocalHttpContext, Task> handler)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(handler);
        var normalized = path.TrimEnd('/');
        var isRoot = normalized.Equals(HttpQueueProtocol.DefaultPath, StringComparison.OrdinalIgnoreCase);
        if ((!isRoot && !normalized.StartsWith(HttpQueueProtocol.DefaultPath + "/", StringComparison.OrdinalIgnoreCase)) ||
            normalized.Any(ch => char.IsControl(ch) || char.IsWhiteSpace(ch) || ch is '?' or '#' or '\\' or '%') ||
            normalized[1..].Split('/').Any(segment => segment is "" or "." or ".."))
        {
            throw new ArgumentException("路由必须是 /omls/ 下的绝对路径，不含查询、片段、转义或相对路径段。", nameof(path));
        }

        Method = new HttpMethod(method).Method.ToUpperInvariant();
        Path = normalized;
        Handler = handler;
    }

    public string Method { get; }
    public string Path { get; }
    public Func<LocalHttpContext, Task> Handler { get; }
}

public static class HttpRouteRegistryExtensions
{
    /// <summary>注册本机 HTTP 路由。主应用桌面激活时自动开放，敏感操作需自行校验授权。</summary>
    public static IServiceCollection AddHttpRoute(
        this IServiceCollection services, string method, string path, Func<LocalHttpContext, Task> handler) =>
        services.AddSingleton(new LocalHttpRoute(method, path, handler));
}
