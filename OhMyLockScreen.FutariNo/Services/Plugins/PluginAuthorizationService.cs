// GPLv3 第 7 条的独立插件链接例外见仓库根目录 LICENSING.md。
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OhMyLockScreen.Core.Abstractions.Services.Plugins;
using OhMyLockScreen.Core.Models.Plugins;
using OhMyLockScreen.Core.Plugins;

namespace OhMyLockScreen.FutariNo.Services.Plugins;

internal sealed class SessionLockedException : Exception;

internal interface IPluginAuthorizationDialog
{
    bool IsDesktopUnlocked { get; }
    Task<AuthorizationChoice> AskAsync(PluginManifest manifest, CancellationToken token);
    Task<bool> ConfirmResetAsync(PluginManifest manifest, bool allowed, CancellationToken token);
}

internal sealed class PluginAuthorizationService(
    PluginCatalog catalog,
    PluginAuthorizationStore? store,
    long applicationStart,
    IPluginAuthorizationDialog dialog,
    ILogger logger,
    TimeProvider? clock = null) : IFutariNoPluginRpc, IDisposable
{
    private readonly Dictionary<string, PluginSnapshot> _startup = new(StringComparer.Ordinal);
    private readonly HashSet<string> _enabled = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _prompt = new(1, 1);
    private readonly TaskCompletionSource _connected = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal void ConfirmSession() => _connected.TrySetResult();

    internal void PrepareStartup(CancellationToken token)
    {
        if (store is null) return;
        PluginSnapshot.RemoveStale(store.SnapshotRoot);
        foreach (var plugin in catalog.ReadActive())
        {
            var id = plugin.Manifest.Id;
            if (string.IsNullOrEmpty(plugin.Manifest.FutarinoAssemblyEntrance) ||
                !plugin.IsEnabled || plugin.IsUninstalling || !_enabled.Add(id)) continue;
            try
            {
                var record = store.Read(id);
                if (record is not { Choice: AuthorizationChoice.Allow })
                {
                    logger.LogDebug("全信任插件 {PluginId} 无有效授权，跳过加载", id);
                    continue;
                }
                // 重连会启动新的 FutariNo，但不会改变经过管道核实的主应用进程创建时间。
                if (record.ApplicationStart >= applicationStart)
                {
                    logger.LogDebug("全信任插件 {PluginId} 需等待主应用重启，跳过加载", id);
                    continue;
                }
                var snapshot = PluginSnapshot.Capture(catalog.RootPath, store.SnapshotRoot, id, token);
                if (record.Digest != snapshot.Digest)
                {
                    snapshot.Dispose();
                    logger.LogInformation("全信任插件 {PluginId} 的包内容已变化，需要重新授权", id);
                    continue;
                }
                _startup.Add(id, snapshot);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning("无法核验全信任插件 {PluginId}，跳过加载，错误类型 {ErrorType}",
                    id, exception.GetType().Name);
            }
        }
        if (_enabled.Count > 0)
        {
            logger.LogInformation("全信任插件授权核验完成，候选 {CandidateCount} 个，通过 {VerifiedCount} 个",
                _enabled.Count, _startup.Count);
        }
    }

    internal void RegisterPlugins(HostBuilderContext context, IServiceCollection services)
    {
        if (store is null || _startup.Count == 0) return;
        var plugins = _startup.Values.Select(snapshot => snapshot.Plugin).ToArray();
        PluginLoader.Initialize(context, services, plugins, store.ConfigRoot, futariNo: true, logger: logger);
    }

    public Task<FutariNoPluginStatus> GetFutariNoPluginStatusAsync(
        string pluginId, CancellationToken cancellationToken = default) =>
        InvokeAsync(pluginId, Operation.Query, cancellationToken);

    public Task<FutariNoPluginStatus> RequestFutariNoPluginAsync(
        string pluginId, CancellationToken cancellationToken = default) =>
        InvokeAsync(pluginId, Operation.Request, cancellationToken);

    public Task<FutariNoPluginStatus> ManageFutariNoPluginAsync(
        string pluginId, CancellationToken cancellationToken = default) =>
        InvokeAsync(pluginId, Operation.Manage, cancellationToken);

    private enum Operation { Query, Request, Manage }

    private async Task<FutariNoPluginStatus> InvokeAsync(string id, Operation operation, CancellationToken token)
    {
        if (store is null || !PluginManifest.IsValidId(id)) return FutariNoPluginStatus.Unavailable;
        await _connected.Task.WaitAsync(token).ConfigureAwait(false);
        if (operation == Operation.Request && !_enabled.Contains(id)) return FutariNoPluginStatus.Unavailable;
        if (operation != Operation.Query && !dialog.IsDesktopUnlocked) return DesktopRequired();
        if (!await _prompt.WaitAsync(0, token).ConfigureAwait(false)) return FutariNoPluginStatus.Unavailable;
        try
        {
            var record = store.Read(id);
            if (record is null && operation != Operation.Request)
            {
                return Status(id, null);
            }
            using var snapshot = await Task.Run(
                () => PluginSnapshot.Capture(catalog.RootPath, store.SnapshotRoot, id, token), token)
                .ConfigureAwait(false);
            if (record?.Digest != snapshot.Digest) record = null;
            var status = Status(id, record);
            if (operation == Operation.Query) return status;
            if (!dialog.IsDesktopUnlocked) return DesktopRequired();

            var manifest = snapshot.Plugin.Manifest;
            if (operation == Operation.Manage)
            {
                if (record is not { Choice: AuthorizationChoice.Allow or AuthorizationChoice.Deny }) return status;
                logger.LogDebug("正在确认是否重置全信任插件 {PluginId} 的授权", manifest.Id);
                var reset = await dialog.ConfirmResetAsync(manifest, record.Choice == AuthorizationChoice.Allow, token);
                if (!reset) return status;
                record = null;
            }
            else
            {
                if (status is not (FutariNoPluginStatus.NotRequested or FutariNoPluginStatus.RevokedPendingRestart))
                {
                    return status;
                }
                logger.LogInformation("正在询问全信任插件 {PluginId} 的加载权限", manifest.Id);
                var answer = await dialog.AskAsync(manifest, token);
                if (answer == AuthorizationChoice.Allow)
                {
                    using var current = await Task.Run(
                        () => PluginSnapshot.Capture(catalog.RootPath, store.SnapshotRoot, id, token), token)
                        .ConfigureAwait(false);
                    if (current.Digest != snapshot.Digest)
                    {
                        logger.LogWarning("全信任插件 {PluginId} 在授权期间发生变化，未保存授权", manifest.Id);
                        return FutariNoPluginStatus.NotRequested;
                    }
                }
                // 另一客户端可能比申请方更晚启动。授权须晚于本次决策的完整冷启动才生效。
                var boundary = answer == AuthorizationChoice.Allow && clock != null
                    ? Math.Max(applicationStart, clock.GetUtcNow().UtcTicks)
                    : applicationStart;
                record = new PluginAuthorization(snapshot.Digest, answer, boundary);
            }

            token.ThrowIfCancellationRequested();
            if (!dialog.IsDesktopUnlocked) return DesktopRequired();
            store.Save(id, record);
            if (operation == Operation.Manage)
            {
                logger.LogInformation("已重置全信任插件 {PluginId} 的授权", manifest.Id);
            }
            else
            {
                logger.LogInformation("已保存全信任插件 {PluginId} 的授权选择", manifest.Id);
            }
            return Status(id, record);
        }
        catch (SessionLockedException)
        {
            return DesktopRequired();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning("无法处理全信任插件授权，操作 {Operation}，错误类型 {ErrorType}",
                operation, exception.GetType().Name);
            return FutariNoPluginStatus.Unavailable;
        }
        finally
        {
            _prompt.Release();
        }
    }

    private FutariNoPluginStatus DesktopRequired()
    {
        logger.LogDebug("桌面未解锁，取消本次全信任插件授权操作");
        return FutariNoPluginStatus.DesktopRequired;
    }

    private FutariNoPluginStatus Status(string id, PluginAuthorization? record)
    {
        _startup.TryGetValue(id, out var snapshot);
        return record switch
        {
            { Choice: AuthorizationChoice.Deny } => FutariNoPluginStatus.Denied,
            { Choice: AuthorizationChoice.Later } when record.ApplicationStart == applicationStart
                => FutariNoPluginStatus.Deferred,
            { Choice: AuthorizationChoice.Allow } when record.ApplicationStart >= applicationStart
                => FutariNoPluginStatus.PendingRestart,
            { Choice: AuthorizationChoice.Allow } when !_enabled.Contains(id) => FutariNoPluginStatus.Allowed,
            { Choice: AuthorizationChoice.Allow } when snapshot?.Plugin.IsLoaded == true
                && snapshot.Digest == record.Digest => FutariNoPluginStatus.Loaded,
            { Choice: AuthorizationChoice.Allow } => FutariNoPluginStatus.Failed,
            _ when snapshot?.Plugin.IsLoaded == true => FutariNoPluginStatus.RevokedPendingRestart,
            _ => FutariNoPluginStatus.NotRequested
        };
    }

    public void Dispose()
    {
        _connected.TrySetCanceled();
        foreach (var snapshot in _startup.Values) snapshot.Dispose();
        _prompt.Dispose();
    }
}
