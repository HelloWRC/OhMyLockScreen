using Microsoft.Extensions.Logging;
using OhMyLockScreen.Core.Plugins;
using OhMyLockScreen.Core.Plugins.Market;
using OhMyLockScreen.Models;
using OhMyLockScreen.Shared.Controls.UI;
using OhMyLockScreen.Shared.Helpers.UI;
using Windows.Storage;
using Windows.UI.Core;
using Windows.UI.Xaml;

namespace OhMyLockScreen.Services.Plugins;

public sealed class PluginMarketService(PluginCatalog catalog, SettingsService settingsService,
    ILogger<PluginMarketService> logger) : IDisposable
{
    private readonly HttpClient _http = new(new HttpClientHandler { UseCookies = false });
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private int _checking;
    private PluginMarketClient? _client;

    private PluginMarketClient Client => _client ??= new PluginMarketClient(_http,
        Path.Combine(ApplicationData.Current.LocalCacheFolder.Path, "PluginIndexes"), logger);
    private Settings Settings => settingsService.Settings;

    public PluginMarketIndex Index { get; private set; } = new();
    public bool IsBusy => _gate.CurrentCount == 0;
    public event EventHandler? Changed;
    public event Action<string?, string, double>? ProgressChanged;
    public event Action<string, string>? DownloadFailed;

    public void NotifyDesktopActivated(Window window)
    {
        if (!Settings.AcceptedPluginNotice || Settings.PluginSources.Length == 0 ||
            DateTimeOffset.UtcNow - Settings.LastPluginIndexRefresh < TimeSpan.FromDays(7) ||
            Interlocked.Exchange(ref _checking, 1) != 0) return;

        _ = CheckUpdatesAsync(window, window.Dispatcher, _lifetime.Token);
    }

    private async Task CheckUpdatesAsync(Window window, CoreDispatcher dispatcher, CancellationToken token)
    {
        try
        {
            await RefreshAsync(true, token).ConfigureAwait(false);
            var updates = GetUpdates().ToArray();
            logger.LogInformation("检查插件更新完成，可更新 {UpdateCount} 项，自动更新 {AutoUpdate}",
                updates.Length, Settings.AutoUpdatePlugins);
            if (updates.Length == 0) return;

            var message = $"有 {updates.Length} 个插件可以更新。请前往设置中的“插件”查看。";
            if (Settings.AutoUpdatePlugins)
            {
                var plan = CreatePlan(updates);
                await InstallAsync(plan, null, token).ConfigureAwait(false);
                message = $"已下载 {updates.Length} 个插件更新，完整重启应用后生效。";
            }

            if (Settings.NotifyPluginUpdates)
            {
                await NotifyAsync(message);
            }
        }
        catch (Exception error)
        {
            if (token.IsCancellationRequested) return;
            logger.LogWarning("自动检查插件更新失败：{Reason}", error.GetType().Name);
            if (Settings.NotifyPluginUpdates) await NotifyAsync("插件更新失败。请在插件设置中查看，或稍后重试。");
        }
        finally
        {
            Volatile.Write(ref _checking, 0);
        }

        async Task NotifyAsync(string message)
        {
            try
            {
                await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                {
                    if (!token.IsCancellationRequested && window.Visible &&
                        window.Content is WindowToastHost { Frame.Content: not MainPage })
                    {
                        window.ShowToast(message);
                    }
                });
            }
            catch (Exception error)
            {
                logger.LogDebug(error, "桌面视图无法显示插件更新通知");
            }
        }
    }

    public async Task RefreshAsync(bool refresh, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var sources = Settings.PluginSources;
            var label = refresh ? "正在刷新插件源" : "正在读取缓存";
            Changed?.Invoke(this, EventArgs.Empty);
            ProgressChanged?.Invoke(null, label, 0);
            var index = await Client.LoadAsync(sources, refresh, new ProgressReporter(this, label), token)
                .ConfigureAwait(false);
            if (sources != Settings.PluginSources)
            {
                logger.LogDebug("插件源配置已变化，放弃本次刷新结果");
                return;
            }
            Index = index;
            if (refresh && sources.Length > 0 && index.Mirrors.Count > 0)
            {
                Settings.LastPluginIndexRefresh = DateTimeOffset.UtcNow;
            }
        }
        finally
        {
            _gate.Release();
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public IEnumerable<PluginManifest> GetUpdates()
    {
        var index = Index;
        foreach (var info in catalog.Plugins)
        {
            if (info.IsEnabled && !info.RestartRequired && !info.IsUninstalling &&
                index.Plugins.TryGetValue(info.Manifest.Id, out var item) && item.IsUpdateFor(info.Manifest))
            {
                yield return item.Manifest;
            }
        }
    }

    public void SetEnabled(string id, bool enabled)
    {
        catalog.SetEnabled(id, enabled);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void SetUninstall(string id, bool uninstall)
    {
        catalog.SetUninstall(id, uninstall);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public IReadOnlyList<PluginManifest> CreatePlan(IEnumerable<PluginManifest> requested)
    {
        var installed = catalog.Plugins.Where(p => !p.IsUninstalling)
            .ToDictionary(p => p.Manifest.Id, p => p.Manifest);
        foreach (var pending in catalog.GetPendingInstalls())
        {
            installed[pending.Id] = pending;
        }

        IReadOnlyList<PluginManifest> plan;
        try
        {
            plan = Index.ResolveInstallPlan(requested, installed.Values);
        }
        catch (InvalidDataException)
        {
            logger.LogWarning("无法生成插件安装计划，请检查依赖关系和版本");
            throw;
        }
        if (catalog.Plugins.Any(p => p.IsUninstalling && plan.Any(m => m.Id == p.Manifest.Id)))
        {
            logger.LogWarning("安装计划包含待移除的插件，取消本次安装");
            throw new InvalidOperationException("本次安装包含正在移除的插件。请先撤销移除。");
        }
        return plan;
    }

    public async Task InstallAsync(IReadOnlyList<PluginManifest> plan,
        IReadOnlyDictionary<string, Stream>? local, CancellationToken token)
    {
        foreach (var manifest in plan)
        {
            manifest.Validate();
        }
        await _gate.WaitAsync(token).ConfigureAwait(false);
        var downloads = new Dictionary<string, FileStream>();
        try
        {
            logger.LogInformation("开始准备安装 {Count} 个插件，其中本地包 {LocalCount} 个", plan.Count, local?.Count ?? 0);
            Changed?.Invoke(this, EventArgs.Empty);
            // Keep all verified packages open until staging so the confirmation applies to these exact files.
            for (var i = 0; i < plan.Count; i++)
            {
                var manifest = plan[i];
                if (local?.ContainsKey(manifest.Id) == true) continue;
                if (!Index.Plugins.TryGetValue(manifest.Id, out var entry) || entry.Manifest != manifest)
                {
                    logger.LogWarning("插件源已变化，取消安装 {PluginId}", PluginManifest.LogId(manifest.Id));
                    throw new InvalidOperationException("插件源已变化，请重新确认安装。");
                }

                var label = $"正在下载 {manifest.Name}（{i + 1}/{plan.Count}）";
                ProgressChanged?.Invoke(manifest.Id, label, 0);
                var stream = CreateTemporaryFile();
                downloads.Add(manifest.Id, stream);
                try
                {
                    await Client.DownloadAsync(entry, stream, new ProgressReporter(this, label, manifest.Id), token)
                        .ConfigureAwait(false);
                }
                catch (Exception error) when (!token.IsCancellationRequested)
                {
                    DownloadFailed?.Invoke(manifest.Id, error.Message);
                    throw;
                }
            }

            foreach (var manifest in plan)
            {
                Stream package = downloads.TryGetValue(manifest.Id, out var file) ? file : local![manifest.Id];
                package.Position = 0;
                ProgressChanged?.Invoke(manifest.Id, $"正在安装 {manifest.Name}", 1);
                await catalog.StageInstallAsync(package, token).ConfigureAwait(false);
            }
            logger.LogInformation("插件包暂存完成，{Count} 项将于主应用重启时生效", plan.Count);
        }
        finally
        {
            foreach (var stream in downloads.Values) stream.Dispose();
            _gate.Release();
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    internal static FileStream CreateTemporaryFile() => new(
        Path.Combine(ApplicationData.Current.TemporaryFolder.Path, Path.GetRandomFileName()),
        FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.DeleteOnClose | FileOptions.Asynchronous);

    public Task<string> LoadReadmeAsync(Uri url, CancellationToken token) => Client.LoadReadmeAsync(url, token);

    public void Dispose()
    {
        _lifetime.Cancel();
        _http.Dispose();
        _lifetime.Dispose();
    }

    private sealed class ProgressReporter(PluginMarketService owner, string label, string? id = null) : IProgress<double>
    {
        public void Report(double value) => owner.ProgressChanged?.Invoke(id, label, value);
    }
}
