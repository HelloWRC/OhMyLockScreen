// Adapted from ClassIsland PluginsSettingsPage, GPL-3.0.
using System.Collections.ObjectModel;
using System.IO.Compression;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using Windows.ApplicationModel.Core;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Automation;
using Windows.UI.Xaml.Media.Imaging;
using FluentIcons.Common;
using Microsoft.Extensions.Logging;
using OhMyLockScreen.Core;
using OhMyLockScreen.Core.Services.Rpc;
using OhMyLockScreen.Core.Abstractions.Services.Plugins;
using OhMyLockScreen.Core.Models.Plugins;
using OhMyLockScreen.Core.Plugins;
using OhMyLockScreen.Core.Plugins.Market;
using OhMyLockScreen.Models;
using OhMyLockScreen.Services;
using OhMyLockScreen.Services.Plugins;
using OhMyLockScreen.Shared.Abstractions.Controls;
using OhMyLockScreen.Shared.Attributes;
using OhMyLockScreen.Shared.Enums.SettingsPages;
using OhMyLockScreen.Shared.Helpers.UI;
using OhMyLockScreen.ViewModels;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Provider;
using Windows.System;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace OhMyLockScreen.Views.SettingsPages;

[FullWidthPage]
[SettingsPageInfo("plugins", "插件", Icon.Apps, SettingsPageCategory.Internal)]
public sealed partial class PluginsSettingsPage : SettingsPageBase
{
    private readonly PluginCatalog _catalog = IAppHost.GetRequiredService<PluginCatalog>();
    private readonly ILogger<PluginsSettingsPage> _logger = IAppHost.GetRequiredService<ILogger<PluginsSettingsPage>>();
    private readonly PluginMarketService _market = IAppHost.GetRequiredService<PluginMarketService>();
    private readonly CoreDispatcher _dispatcher;
    private readonly Dictionary<string, string> _downloadErrors = [];
    private ListView? _sourceList;
    private bool _changingList;
    private bool _showDetails;
    private bool _dragActive;
    private bool _canDrop;
    private int _dragGeneration;
    private bool _restartPrompt;
    private CancellationTokenSource? _lifetime;
    private CancellationTokenSource? _details;
    private FrameworkElement? _detailsView;
    private PluginItemViewModel[] _items = [];
    private bool _handling;

    public ObservableCollection<PluginSourceEditor> Sources { get; } = [];
    public Settings Settings { get; } = IAppHost.GetRequiredService<SettingsService>().Settings;

    public PluginsSettingsPage()
    {
        _dispatcher = Dispatcher;
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        if (_lifetime != null) return;
        _lifetime = new CancellationTokenSource();
        _market.Changed += OnMarketChanged;
        _market.ProgressChanged += OnProgress;
        _market.DownloadFailed += OnDownloadFailed;
        if (Settings.AcceptedPluginNotice) ShowManagement();
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        if (IsLoaded) return;
        _market.Changed -= OnMarketChanged;
        _market.ProgressChanged -= OnProgress;
        _market.DownloadFailed -= OnDownloadFailed;
        _lifetime?.Cancel();
        _lifetime?.Dispose();
        _lifetime = null;
        _detailsView = null;
        _details?.Cancel();
        _details?.Dispose();
        _details = null;
        _handling = false;
        InstallDialog.Hide();
        RestartDialog.Hide();
        ResetDrag();
        ParsingOverlay.Visibility = Visibility.Collapsed;
    }

    private void OnAcceptNotice(object sender, RoutedEventArgs args)
    {
        Settings.AcceptedPluginNotice = true;
        ShowManagement();
    }

    private void ShowManagement()
    {
        Notice.Visibility = Visibility.Collapsed;
        Management.Visibility = Visibility.Visible;
        UpdateLayoutMode();
        Render();
        if (!_market.IsBusy) Run(token => _market.RefreshAsync(false, token));
    }

    private void OnMarketChanged(object? sender, EventArgs args)
    {
        if (_lifetime is { } lifetime) _ = OnViewAsync(lifetime.Token, Render);
    }

    private void OnProgress(string? id, string label, double value)
    {
        if (_lifetime is not { } lifetime) return;
        _ = OnViewAsync(lifetime.Token, () =>
        {
            OperationProgress.IsIndeterminate = id == null && value == 0;
            OperationProgress.Value = Math.Clamp(value, 0, 1);
            AutomationProperties.SetName(OperationProgress, label);
            if (id == null) return;
            _downloadErrors.Remove(id);
            foreach (var item in _items.Where(item => item.Manifest.Id == id))
            {
                item.DownloadError = "";
                item.IsDownloading = true;
                item.DownloadProgress = OperationProgress.Value;
            }
        });
    }

    private void OnDownloadFailed(string id, string error)
    {
        if (_lifetime is not { } lifetime) return;
        _ = OnViewAsync(lifetime.Token, () =>
        {
            _downloadErrors[id] = error;
            foreach (var item in _items.Where(item => item.Manifest.Id == id))
            {
                item.IsDownloading = false;
                item.DownloadError = error;
            }
        });
    }

    private void Render()
    {
        RefreshButton.IsEnabled = !_market.IsBusy && Settings.PluginSources.Length > 0;
        OperationProgress.Visibility = _market.IsBusy ? Visibility.Visible : Visibility.Collapsed;
        if (_market.IsBusy) return;

        var index = _market.Index;
        var pending = _catalog.GetPendingInstalls().DistinctBy(p => p.Id).ToDictionary(p => p.Id);
        var local = _catalog.Plugins.ToDictionary(p => p.Manifest.Id);
        _items = local.Keys.Union(pending.Keys)
            .Select(id => new PluginItemViewModel(local.GetValueOrDefault(id), pending.GetValueOrDefault(id),
                index.Plugins.GetValueOrDefault(id), false))
            .Concat(index.Plugins.Select(pair => new PluginItemViewModel(local.GetValueOrDefault(pair.Key),
                pending.GetValueOrDefault(pair.Key), pair.Value, true)))
            .OrderByDescending(item => item.HasUpdate)
            .ThenBy(item => item.Manifest.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
        foreach (var item in _items)
        {
            item.DownloadError = _downloadErrors.GetValueOrDefault(item.Manifest.Id, "");
        }
        var errors = _catalog.Errors.Concat(index.Errors).Distinct().ToArray();
        ErrorNotice.IsOpen = errors.Length > 0;
        ErrorNotice.Title = errors.Length > 1 ? $"有 {errors.Length} 项未能加载" : "部分插件或插件源未能加载";
        ErrorNotice.Message = errors.FirstOrDefault() ?? "";
        Filter();
    }

    private void Filter()
    {
        if (_lifetime == null) return;
        var market = Category.SelectedIndex == 0;
        var text = SearchBox.Text.Trim();
        var matches = _items.Where(item => item.InMarket == market && item.Matches(text)).ToArray();
        var previous = PluginList.SelectedItem as PluginItemViewModel;
        var selected = matches.FirstOrDefault(item => item.Manifest.Id == previous?.Manifest.Id);
        if (selected != null && previous != null && selected.DetailTabs.Length == previous.DetailTabs.Length)
        {
            selected.DetailTabIndex = previous.DetailTabIndex;
        }

        _changingList = true;
        try
        {
            PluginList.ItemsSource = matches;
            PluginList.SelectedItem = selected;
        }
        finally
        {
            _changingList = false;
        }

        ShowDetails(selected, _showDetails && selected != null);
        EmptyPanel.Visibility = matches.Length == 0 && !_market.IsBusy ? Visibility.Visible : Visibility.Collapsed;
        if (matches.Length > 0) return;

        var noSources = market && Settings.PluginSources.Length == 0;
        var noInstalled = !market && !_items.Any(item => !item.InMarket);
        EmptyTitle.Text = noSources ? "还没有添加插件源"
            : noInstalled ? "还没有安装任何插件，不妨去插件市场看看吧"
            : "找不到符合条件的插件，请调整筛选条件后重试";
        EmptyAction.Visibility = noSources || noInstalled ? Visibility.Visible : Visibility.Collapsed;
        EmptyActionLabel.Text = noSources ? "管理插件源" : "前往插件市场";
    }

    private void OnCategoryChanged(object sender, SelectionChangedEventArgs args) => Filter();
    private void OnSearchChanged(object sender, TextChangedEventArgs args) => Filter();

    private void OnSearchKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key != VirtualKey.Enter) return;
        args.Handled = true;
        Filter();
        Category.Focus(FocusState.Keyboard);
    }

    private void OnEmptyAction(object sender, RoutedEventArgs args)
    {
        if (Category.SelectedIndex == 0) OnManageSources(sender, args);
        else Category.SelectedIndex = 0;
    }

    private void OnRefresh(object sender, RoutedEventArgs args) => Run(token => _market.RefreshAsync(true, token));
    private void OnReadCache(object sender, RoutedEventArgs args) => Run(token => _market.RefreshAsync(false, token));

    private void OnUpdateSettings(object sender, RoutedEventArgs args) => OpenDrawer("UpdateSettingsDrawer");

    private void OnManageSources(object sender, RoutedEventArgs args)
    {
        if (_market.IsBusy) return;
        Sources.Clear();
        foreach (var source in Settings.PluginSources)
        {
            var mirrors = _market.Index.Mirrors.GetValueOrDefault(source) ?? [];
            Sources.Add(new PluginSourceEditor
            {
                Url = source.Url,
                Mirrors = mirrors,
                Mirror = mirrors.Contains(source.Mirror) ? source.Mirror : mirrors.FirstOrDefault()
            });
        }
        OpenDrawer("PluginSourcesDrawer");
    }

    private void OnDrawerLoaded(object sender, RoutedEventArgs args)
    {
        var drawer = (FrameworkElement)sender;
        _sourceList = drawer.FindName("SourceList") as ListView;
        var width = _sourceList == null ? 320 : 500;
        var window = Window.Current;
        void Resize(object? _, WindowSizeChangedEventArgs? change) =>
            drawer.Width = Math.Clamp(window.Bounds.Width - 32, 0, width);
        Resize(null, null);
        window.SizeChanged += Resize;
        drawer.Unloaded += Detach;

        void Detach(object sender, RoutedEventArgs args)
        {
            if (drawer.IsLoaded) return;
            window.SizeChanged -= Resize;
            drawer.Unloaded -= Detach;
        }
    }

    private void OnAddSource(object sender, RoutedEventArgs args)
    {
        var source = new PluginSourceEditor();
        Sources.Add(source);
        if (_sourceList == null) return;
        _sourceList.SelectedItem = source;
        _sourceList.ScrollIntoView(source);
    }

    private void OnSourceFocus(object sender, RoutedEventArgs args)
    {
        if (_sourceList != null && sender is FrameworkElement { DataContext: PluginSourceEditor source })
        {
            _sourceList.SelectedItem = source;
        }
    }

    private void OnDeleteSource(object sender, RoutedEventArgs args)
    {
        if (_sourceList?.SelectedItem is PluginSourceEditor source) Sources.Remove(source);
        else this.ShowToast("请先选择要删除的插件源。");
    }

    private void OnSaveSources(object sender, RoutedEventArgs args)
    {
        var sources = Sources.Where(source => !string.IsNullOrWhiteSpace(source.Url))
            .Select(source => new PluginSource(source.Url.Trim(), source.Mirror)).ToArray();
        if (sources.Any(s => !PluginMarketClient.IsWebAddress(s.Url)))
        {
            this.ShowToast("请输入有效的 HTTP 或 HTTPS 索引地址。");
            return;
        }
        if (sources.Select(s => s.Url).Distinct().Count() != sources.Length)
        {
            this.ShowToast("请删除重复的插件源地址。");
            return;
        }

        Settings.PluginSources = sources;
        Settings.LastPluginIndexRefresh = default;
        CloseDrawer();
        Run(token => _market.RefreshAsync(true, token));
    }

    private void OnPickPackages(object sender, RoutedEventArgs args)
    {
        Run(async token =>
        {
            var picker = new FileOpenPicker();
            picker.FileTypeFilter.Add(PluginCatalog.PackageExtension);
            var files = await picker.PickMultipleFilesAsync();
            if (files.Count > 0) await InstallLocalAsync(files, token).ConfigureAwait(false);
        });
    }

    private async void OnDragEnterPackages(object sender, DragEventArgs args)
    {
        if (_lifetime == null || _dragActive || _handling || _market.IsBusy ||
            !args.DataView.Contains(StandardDataFormats.StorageItems)) return;

        var generation = ++_dragGeneration;
        var token = _lifetime.Token;
        _dragActive = true;
        var deferral = args.GetDeferral();
        try
        {
            var files = await args.DataView.GetStorageItemsAsync();
            var count = files.OfType<StorageFile>().Count(IsPluginPackage);
            await OnViewAsync(token, () =>
            {
                if (_dragGeneration != generation) return;
                _canDrop = count > 0;
                DragIcon.Icon = _canDrop ? Icon.DocumentAdd : Icon.DocumentDismiss;
                DragHint.Text = _canDrop ? $"松开以安装 {count} 个插件" : $"仅支持 {PluginCatalog.PackageExtension} 插件包";
                DragSubHint.Text = count == 0 ? "请拖入插件包文件" :
                    count < files.Count ? $"将忽略 {files.Count - count} 个不受支持的文件" :
                    $"支持多选（{PluginCatalog.PackageExtension}）";
                DragCount.Text = $"共 {files.Count} 个文件";
                DragOverlay.Visibility = Visibility.Visible;
                OnDragOverPackages(sender, args);
            });
        }
        catch (Exception)
        {
            // 部分拖放来源仅允许在 Drop 时读取文件。
            await OnViewAsync(token, () =>
            {
                if (_dragGeneration == generation) _canDrop = true;
            });
        }
        finally
        {
            deferral.Complete();
        }
    }

    private static bool IsPluginPackage(StorageFile file) =>
        file.FileType.Equals(PluginCatalog.PackageExtension, StringComparison.OrdinalIgnoreCase);

    private void OnDragOverPackages(object sender, DragEventArgs args)
    {
        if (!args.DataView.Contains(StandardDataFormats.StorageItems)) return;
        args.Handled = true;
        args.AcceptedOperation = _canDrop && !_handling && !_market.IsBusy ? DataPackageOperation.Copy : DataPackageOperation.None;
        args.DragUIOverride.Caption = "安装 .omls-plugin 插件包";
    }

    private void ResetDrag()
    {
        _dragGeneration++;
        _dragActive = false;
        _canDrop = false;
        DragOverlay.Visibility = Visibility.Collapsed;
    }

    private void OnDragLeavePackages(object sender, DragEventArgs args) => ResetDrag();

    private void OnDropPackages(object sender, DragEventArgs args)
    {
        ResetDrag();
        if (_handling || _market.IsBusy || !args.DataView.Contains(StandardDataFormats.StorageItems)) return;
        args.Handled = true;
        args.AcceptedOperation = DataPackageOperation.Copy;
        Run(async token =>
        {
            var deferral = args.GetDeferral();
            IReadOnlyList<IStorageItem> items;
            try
            {
                items = await args.DataView.GetStorageItemsAsync();
            }
            finally
            {
                deferral.Complete();
            }
            var files = items.OfType<StorageFile>()
                .Where(IsPluginPackage)
                .ToArray();
            if (files.Length == 0) throw new InvalidDataException("请拖入 .omls-plugin 插件包。");
            await InstallLocalAsync(files, token).ConfigureAwait(false);
        });
    }

    private async Task InstallLocalAsync(IEnumerable<StorageFile> files, CancellationToken token)
    {
        await OnViewAsync(token, () => ParsingOverlay.Visibility = Visibility.Visible);
        var packages = new Dictionary<string, Stream>();
        var manifests = new List<PluginManifest>();
        var warnings = new List<string>();
        try
        {
            foreach (var file in files)
            {
                token.ThrowIfCancellationRequested();
                var copy = PluginMarketService.CreateTemporaryFile();
                try
                {
                    await using var source = await file.OpenStreamForReadAsync().ConfigureAwait(false);
                    if (source.Length > 512L * 1024 * 1024) throw new InvalidDataException("插件包过大。");
                    await source.CopyToAsync(copy, token).ConfigureAwait(false);
                    copy.Position = 0;
                    var manifest = PluginCatalog.InspectPackage(copy);
                    copy.Position = 0;
                    if (!packages.TryAdd(manifest.Id, copy))
                    {
                        throw new InvalidDataException($"已选择过 {manifest.Id}，本次将跳过重复的插件包。");
                    }
                    manifests.Add(manifest);
                }
                catch (Exception error)
                {
                    copy.Dispose();
                    token.ThrowIfCancellationRequested();
                    _logger.LogWarning("读取本地插件包失败，异常类型 {ErrorType}", error.GetType().Name);
                    warnings.Add($"{file.Name}：{error.Message}");
                }
            }
            if (manifests.Count == 0) throw new InvalidDataException(string.Join(Environment.NewLine, warnings));
            await ConfirmInstallAsync(manifests, packages, warnings, token).ConfigureAwait(false);
        }
        finally
        {
            foreach (var stream in packages.Values) stream.Dispose();
            await OnViewAsync(token, () => ParsingOverlay.Visibility = Visibility.Collapsed);
        }
    }

    private void OnInstallFromMarket(object sender, RoutedEventArgs args)
    {
        if (((FrameworkElement)sender).DataContext is not PluginItemViewModel { IsInstallActionEnabled: true, Market: { } market }) return;
        Run(token => ConfirmInstallAsync(new[] { market.Manifest }, null, [], token));
    }

    private void OnUpdateAll(object sender, RoutedEventArgs args)
    {
        Run(async token =>
        {
            var updates = _market.GetUpdates().ToArray();
            if (updates.Length == 0)
            {
                this.ShowToast("没有可更新的已启用插件。");
                return;
            }
            await ConfirmInstallAsync(updates, null, [], token).ConfigureAwait(false);
        });
    }

    private async Task ConfirmInstallAsync(IReadOnlyList<PluginManifest> requested,
        IReadOnlyDictionary<string, Stream>? packages, List<string> warnings, CancellationToken token)
    {
        var plan = _market.CreatePlan(requested);
        var required = plan.SelectMany(p => p.Dependencies).Where(d => d.IsRequired).Select(d => d.Id).ToHashSet();
        foreach (var dependency in _catalog.Plugins.Where(p => required.Contains(p.Manifest.Id) && !p.IsEnabled))
        {
            warnings.Add($"需要先启用依赖插件 {dependency.Manifest.Name}。");
        }
        var previews = new List<PluginInstallPreview>();
        foreach (var manifest in plan)
        {
            var local = packages?.GetValueOrDefault(manifest.Id);
            var market = local == null ? _market.Index.Plugins[manifest.Id] : null;
            var icon = local == null ? null : await ReadIconAsync(manifest, local, token).ConfigureAwait(false);
            await OnViewAsync(token, () =>
            {
                var preview = new PluginInstallPreview(manifest, market == null ? "本地文件" : new Uri(market.Source.Url).Host,
                    !requested.Contains(manifest));
                if (market?.Icon != null) preview.Icon = new BitmapImage(market.Icon);
                else if (icon != null) preview.IconBytes = icon;
                previews.Add(preview);
            });
        }

        foreach (var preview in previews.Where(p => p.IconBytes != null))
        {
            await preview.LoadIconAsync(_dispatcher, _logger, token).ConfigureAwait(false);
        }

        IAsyncOperation<ContentDialogResult>? dialog = null;
        await OnViewAsync(token, () =>
        {
            ParsingOverlay.Visibility = Visibility.Collapsed;
            InstallPreview.ItemsSource = previews;
            PreviewWarnings.Text = string.Join(Environment.NewLine, warnings);
            PreviewWarnings.Visibility = warnings.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            InstallDialog.XamlRoot = XamlRoot;
            dialog = InstallDialog.ShowAsync();
        });
        if (dialog == null || await dialog != ContentDialogResult.Primary) return;
        await _market.InstallAsync(plan, packages, token).ConfigureAwait(false);
        await OnViewAsync(token, () =>
        {
            if (packages != null)
            {
                Category.SelectedIndex = 1;
                SearchBox.Text = "";
            }
        });
        await PromptForRestartAsync(token).ConfigureAwait(false);
    }

    private async Task<byte[]?> ReadIconAsync(PluginManifest manifest, Stream package, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(manifest.Icon)) return null;
        try
        {
            using var archive = new ZipArchive(package, ZipArchiveMode.Read, leaveOpen: true);
            var entry = archive.GetEntry(manifest.Icon.Replace('\\', '/'));
            if (entry is not { Length: > 0 and <= 2097152 }) return null;
            await using var input = entry.Open();
            var bytes = new byte[entry.Length];
            await input.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
            return bytes;
        }
        catch (InvalidDataException)
        {
            _logger.LogWarning("无法读取插件 {PluginId} 的预览图标", PluginManifest.LogId(manifest.Id));
            return null;
        }
    }

    private void OnRestart(object sender, RoutedEventArgs args) => Run(PromptForRestartAsync);

    private async Task PromptForRestartAsync(CancellationToken token)
    {
        IAsyncOperation<ContentDialogResult>? dialog = null;
        try
        {
            await OnViewAsync(token, () =>
            {
                if (_restartPrompt) return;
                RestartDialog.XamlRoot = XamlRoot;
                dialog = RestartDialog.ShowAsync();
                _restartPrompt = true;
            });
            if (dialog == null || await dialog != ContentDialogResult.Primary) return;

            var saved = false;
            await OnViewAsync(token, () =>
            {
                try
                {
                    var scenes = IAppHost.GetRequiredService<ISceneService>();
                    scenes.FlushPending();
                    if (scenes.GetScenes().Any(s => scenes.HasPendingChanges(s.Id)))
                        throw new IOException("仍有场景未保存，请稍后重试。");
                    IAppHost.GetRequiredService<SettingsService>().SaveSettings("插件更改");
                    saved = true;
                }
                catch (Exception error)
                {
                    this.ShowErrorToast("保存失败，已取消重启", error);
                }
            });
            if (!saved) return;
            try
            {
                await Hosting.DesktopRestart.PrepareAsync(token);
                IAsyncOperation<AppRestartFailureReason>? restart = null;
                await OnViewAsync(token, () => restart = CoreApplication.RequestRestartAsync(""));
                if (restart == null) throw new InvalidOperationException("无法请求系统重启应用。");
                var reason = await restart;
                await OnViewAsync(token, () => this.ShowToast($"无法自动重启（{reason}），请完整退出后重新打开应用。"));
            }
            finally
            {
                // 成功重启会结束当前进程，只有未能重启时才会返回这里。
                IAppHost.TryGetService<RpcConnection>()?.Resume();
                await OnViewAsync(token, () =>
                {
                    _ = Hosting.DesktopRestart.RestoreAsync(Window.Current);
                });
            }
        }
        finally
        {
            if (dialog != null) await OnViewAsync(token, () => _restartPrompt = false);
        }
    }

    private void OnLayoutSizeChanged(object sender, SizeChangedEventArgs args) => UpdateLayoutMode();

    private void UpdateLayoutMode()
    {
        var state = LayoutRoot.ActualWidth > 800 ? "Wide" : _showDetails ? "CompactDetails" : "CompactList";
        VisualStateManager.GoToState(this, state, false);
    }

    internal bool TryCloseDetails()
    {
        if (!_showDetails || LayoutRoot.ActualWidth > 800) return false;
        _showDetails = false;
        UpdateLayoutMode();
        PluginList.Focus(FocusState.Programmatic);
        return true;
    }

    private void OnBackToList(object sender, RoutedEventArgs args) => TryCloseDetails();

    private void OnPluginClick(object sender, ItemClickEventArgs args)
    {
        if (args.ClickedItem is PluginItemViewModel item) ShowDetails(item, true);
    }

    private void OnPluginSelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_changingList || _lifetime == null) return;
        var selected = PluginList.SelectedItem as PluginItemViewModel;
        ShowDetails(selected, selected != null);
    }

    private void ShowDetails(PluginItemViewModel? item, bool open)
    {
        _showDetails = open;
        NoSelection.Visibility = item == null ? Visibility.Visible : Visibility.Collapsed;
        SelectedPlugin.Visibility = item == null ? Visibility.Collapsed : Visibility.Visible;
        if (SelectedPlugin.Content != item)
        {
            _details?.Cancel();
            _details?.Dispose();
            _details = null;
            SelectedPlugin.Content = item;
            if (item != null) LoadDetails(item);
        }
        UpdateLayoutMode();
    }

    private void OnDetailsLoaded(object sender, RoutedEventArgs args)
    {
        if (_lifetime == null || sender is not FrameworkElement view) return;
        _detailsView = view;
        if (_details == null && SelectedPlugin.Content is PluginItemViewModel item) LoadDetails(item);
    }

    private void LoadDetails(PluginItemViewModel item)
    {
        if (_lifetime == null || _details != null) return;
        _details = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _ = ReadDetailsAsync(item, _details.Token);
        if (item.HasFutariNo)
        {
            item.CanManageAuthorization = false;
            item.Authorization = "正在查询…";
            _ = UpdateAuthorizationAsync(item, false, _details.Token);
        }
    }

    private void OnCloseDrawer(object sender, RoutedEventArgs args) => CloseDrawer();

    private void OnDetailsUnloaded(object sender, RoutedEventArgs args)
    {
        if (sender is not FrameworkElement { IsLoaded: false } || !ReferenceEquals(_detailsView, sender)) return;
        _detailsView = null;
        _details?.Cancel();
        _details?.Dispose();
        _details = null;
    }

    private async Task ReadDetailsAsync(PluginItemViewModel item, CancellationToken token)
    {
        string text;
        try
        {
            text = "";
            if (item.InMarket && item.Market?.Readme is { } uri)
            {
                text = await _market.LoadReadmeAsync(uri, token).ConfigureAwait(false);
            }
            else if (item.Local != null && !string.IsNullOrWhiteSpace(item.Local.Manifest.Readme))
            {
                var path = PluginFiles.Resolve(item.Local.DirectoryPath, item.Local.Manifest.Readme);
                if (File.Exists(path))
                {
                    if (new FileInfo(path).Length > 1024 * 1024) throw new InvalidDataException();
                    text = await File.ReadAllTextAsync(path, token).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        catch (Exception error)
        {
            if (!item.InMarket || item.Market?.Readme == null)
            {
                _logger.LogWarning("无法读取插件 {PluginId} 的本地说明，异常类型 {ErrorType}",
                    PluginManifest.LogId(item.Manifest.Id), error.GetType().Name);
            }
            text = "无法读取插件说明。";
        }
        await OnViewAsync(token, () => item.Readme = string.IsNullOrWhiteSpace(text) ? "暂无说明" : text);
    }

    private void OnManageAuthorization(object sender, RoutedEventArgs args)
    {
        if (_details != null && ((FrameworkElement)sender).DataContext is PluginItemViewModel item)
        {
            item.CanManageAuthorization = false;
            _ = UpdateAuthorizationAsync(item, true, _details.Token);
        }
    }

    private async Task UpdateAuthorizationAsync(PluginItemViewModel item, bool manage, CancellationToken token)
    {
        FutariNoPluginStatus status;
        try
        {
            var rpc = IAppHost.GetRequiredService<IFutariNoPluginRpc>();
            status = manage
                ? await rpc.ManageFutariNoPluginAsync(item.Manifest.Id, token).ConfigureAwait(false)
                : await rpc.GetFutariNoPluginStatusAsync(item.Manifest.Id, token).ConfigureAwait(false);
        }
        catch (Exception) { status = FutariNoPluginStatus.Unavailable; }
        await OnViewAsync(token, () =>
        {
            item.Authorization = status switch
            {
                FutariNoPluginStatus.NotRequested => "未申请",
                FutariNoPluginStatus.DesktopRequired => "请解锁后在桌面操作。",
                FutariNoPluginStatus.Deferred => "已选择稍后再说，插件可在下次启动时重新申请。",
                FutariNoPluginStatus.Denied => "已拒绝",
                FutariNoPluginStatus.PendingRestart => "已允许，完整重启应用后生效。",
                FutariNoPluginStatus.Loaded => "已允许，正在运行",
                FutariNoPluginStatus.Allowed => "已允许，尚未运行。",
                FutariNoPluginStatus.RevokedPendingRestart => "已撤销，完整重启应用后停止运行。",
                FutariNoPluginStatus.Failed => "已允许，加载失败。",
                _ => "暂时无法查询，请稍后重新打开详情。"
            };
            item.CanManageAuthorization = status is FutariNoPluginStatus.Denied or FutariNoPluginStatus.PendingRestart
                or FutariNoPluginStatus.Loaded or FutariNoPluginStatus.Allowed or FutariNoPluginStatus.Failed;
        });
    }

    private void OnEnabledToggled(object sender, RoutedEventArgs args)
    {
        if (sender is not ToggleSwitch { IsLoaded: true, DataContext: PluginItemViewModel item } toggle ||
            !item.CanToggle || item.IsEnabled == toggle.IsOn) return;
        ChangePlugin(sender, false);
    }

    private void OnTogglePlugin(object sender, RoutedEventArgs args) => ChangePlugin(sender, false);
    private void OnRemovePlugin(object sender, RoutedEventArgs args) => ChangePlugin(sender, true);

    private void ChangePlugin(object sender, bool remove)
    {
        if (((FrameworkElement)sender).DataContext is not PluginItemViewModel { Local: { } plugin }) return;
        if (_handling || _market.IsBusy)
        {
            if (sender is CheckBox toggle) toggle.IsChecked = plugin.IsEnabled;
            if (sender is ToggleSwitch control) control.IsOn = plugin.IsEnabled;
            return;
        }
        Run(async token =>
        {
            if (remove)
            {
                _market.SetUninstall(plugin.Manifest.Id, !plugin.IsUninstalling);
                if (plugin.IsUninstalling) await PromptForRestartAsync(token);
            }
            else
            {
                _market.SetEnabled(plugin.Manifest.Id, !plugin.IsEnabled);
            }
        });
    }

    private void OnWebsite(object sender, RoutedEventArgs args)
    {
        if (((FrameworkElement)sender).DataContext is not PluginItemViewModel { HasWebsite: true } item) return;
        Run(async _ =>
        {
            if (!await Launcher.LaunchUriAsync(new Uri(item.Manifest.Url))) throw new IOException("无法打开项目主页。");
        });
    }

    private void OnOpenRootFolder(object sender, RoutedEventArgs args) => OpenFolder(_catalog.RootPath);

    private void OnOpenPluginFolder(object sender, RoutedEventArgs args)
    {
        if (((FrameworkElement)sender).DataContext is PluginItemViewModel { Local: { } plugin })
            OpenFolder(_catalog.RootPath, plugin.Manifest.Id);
    }

    private void OnOpenConfigFolder(object sender, RoutedEventArgs args)
    {
        if (((FrameworkElement)sender).DataContext is PluginItemViewModel { Local: { } plugin })
            OpenFolder(_catalog.ConfigsPath, plugin.Manifest.Id);
    }

    private void OpenFolder(string root, string? pluginId = null)
    {
        Run(async token =>
        {
            var path = pluginId == null ? root : PluginFiles.Resolve(root, pluginId);
            Directory.CreateDirectory(path);
            var folder = await StorageFolder.GetFolderFromPathAsync(path);
            IAsyncOperation<bool>? operation = null;
            await OnViewAsync(token, () => operation = Launcher.LaunchFolderAsync(folder));
            if (operation != null && !await operation) throw new IOException("无法打开文件夹。");
        });
    }

    private void OnExport(object sender, RoutedEventArgs args)
    {
        if (((FrameworkElement)sender).DataContext is not PluginItemViewModel { Local: { } plugin }) return;
        Run(async token =>
        {
            var picker = new FileSavePicker { SuggestedFileName = plugin.Manifest.Id };
            picker.FileTypeChoices.Add("OhMyLockScreen 插件包", [PluginCatalog.PackageExtension]);
            picker.DefaultFileExtension = PluginCatalog.PackageExtension;
            var file = await picker.PickSaveFileAsync();
            if (file == null) return;
            CachedFileManager.DeferUpdates(file);
            await using (var stream = await file.OpenStreamForWriteAsync().ConfigureAwait(false))
            {
                stream.SetLength(0);
                await _catalog.ExportAsync(plugin.Manifest.Id, stream, token).ConfigureAwait(false);
            }
            var status = await CachedFileManager.CompleteUpdatesAsync(file);
            if (status is not (FileUpdateStatus.Complete or FileUpdateStatus.CompleteAndRenamed))
                throw new IOException("无法保存插件包。");
            await OnViewAsync(token, () => this.ShowSuccessToast("插件包已导出。"));
        });
    }

    private async void Run(Func<CancellationToken, Task> action)
    {
        if (_lifetime is not { } lifetime || _handling) return;
        if (_market.IsBusy)
        {
            this.ShowToast("请等待当前插件操作完成。");
            return;
        }

        var token = lifetime.Token;
        _handling = true;
        try
        {
            await action(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            await OnViewAsync(token, () => this.ShowErrorToast("插件操作失败", error));
        }
        finally
        {
            await OnViewAsync(token, () => _handling = false);
        }
    }

    private async Task OnViewAsync(CancellationToken token, Action update)
    {
        if (token.IsCancellationRequested) return;
        try
        {
            if (_dispatcher.HasThreadAccess) Apply();
            else await _dispatcher.TryRunAsync(CoreDispatcherPriority.Normal, Apply);
        }
        catch (Exception error)
        {
            System.Diagnostics.Debug.WriteLine($"无法更新插件设置页：{error}");
        }

        void Apply()
        {
            if (!token.IsCancellationRequested && IsLoaded) update();
        }
    }
}

public sealed class PluginInstallPreview(PluginManifest manifest, string source, bool dependency)
{
    public string Name => manifest.Name + (dependency ? "（必需依赖）" : "");
    public string Version => $"v{manifest.Version}";
    public string Description => manifest.Description;
    public string Details => string.Join(" · ", new[] { manifest.Author, manifest.Id, source,
        string.IsNullOrWhiteSpace(manifest.FutarinoAssemblyEntrance) ? "" : "可能申请使用系统集成权限" }
        .Where(value => !string.IsNullOrWhiteSpace(value)));
    public BitmapImage? Icon { get; internal set; }
    public bool HasIcon => Icon != null;
    internal byte[]? IconBytes { get; set; }

    internal async Task LoadIconAsync(CoreDispatcher dispatcher, ILogger logger, CancellationToken token)
    {
        using var stream = new MemoryStream(IconBytes!);
        using var source = stream.AsRandomAccessStream();
        try
        {
            IAsyncAction? load = null;
            await dispatcher.TryRunAsync(CoreDispatcherPriority.Normal, () =>
            {
                if (token.IsCancellationRequested) return;
                Icon = new BitmapImage { DecodePixelWidth = 96 };
                load = Icon.SetSourceAsync(source);
            });
            if (load != null) await load;
        }
        catch (Exception error)
        {
            logger.LogWarning("无法解码插件 {PluginId} 的预览图标，异常类型 {ErrorType}",
                PluginManifest.LogId(manifest.Id), error.GetType().Name);
            Icon = null;
        }
        IconBytes = null;
    }
}
