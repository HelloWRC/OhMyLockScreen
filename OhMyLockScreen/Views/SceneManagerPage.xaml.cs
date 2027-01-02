using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml.Controls;
using OhMyLockScreen.Controls.SceneManager;
using OhMyLockScreen.Controls.Update;
using OhMyLockScreen.Helpers.UI;
using OhMyLockScreen.Services;
using OhMyLockScreen.Services.Display;
using OhMyLockScreen.Services.LockScreenProvider;
using OhMyLockScreen.Services.Scene;
using OhMyLockScreen.Core;
using OhMyLockScreen.Core.Abstractions.Services.Rpc;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using OhMyLockScreen.Shared.Controls.UI;
using OhMyLockScreen.Shared.Helpers.UI;
using OhMyLockScreen.Shared.Models.Scene;
using OhMyLockScreen.Shared.Models.UI;
using OhMyLockScreen.Core.Models.WallpaperEngine;
using OhMyLockScreen.ViewModels;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Provider;
using Windows.System;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace OhMyLockScreen.Views;

/// <summary>应用桌面主页：展示、筛选、切换、导入导出及管理锁屏场景。</summary>
public sealed partial class SceneManagerPage : Page
{
    private static readonly Uri SponsorUri = new("https://afdian.com/a/HelloWRC");
    private static readonly Uri DiscussionsShowcaseUri = new("https://github.com/HelloWRC/OhMyLockScreen/discussions/categories/%E4%BD%9C%E5%93%81%E5%B1%95%E7%A4%BA");
    private static readonly Uri QqGroupUri = new("https://qm.qq.com/q/deGCj77jv");

    private readonly SceneService _scenes;
    private readonly ISceneBlobStorageService _blobs;
    private readonly IDisplayTopologyService? _displayTopology;
    private readonly IMonitorSceneBindingService? _monitorBindings;
    private readonly ILogger<SceneManagerPage> _logger;
    private readonly HashSet<SceneService.PreviewRequest> _failedPreviews = [];
    private CancellationTokenSource? _previewCancellation;
    private CancellationTokenSource? _refreshCancellation;
    private readonly DiagnosticService _diagnostics;
    private readonly LockScreenReplacementService _lockScreenReplacement;
    private readonly ScenePackageImportQueue _importQueue;
    private readonly SceneListMotionController _listMotion;
    private readonly WallpaperEngineImportService _wallpaperEngineImport;
    private readonly SemaphoreSlim _dialogGate = new(1, 1);
    private Window? _window;
    private CoreDispatcher? _dispatcher;
    private bool _loaded;
    private bool _processingImportQueue;
    private bool _suppressServiceChangeRefresh;
    private int _lockScreenStatusRequest;
    private bool? _lastLockScreenEnabled;
    private CancellationTokenSource? _wallpaperEngineImportCancellation;
    private WallpaperEngineImportRequestedEventArgs? _pendingWallpaperImport;
    private SystemNavigationManager? _navigation;
    private long _drawerCallback;

    public SceneManagerViewModel ViewModel { get; }
    public string DisplayVersion => App.AppVersionLong;

    public SceneManagerPage()
    {
        _scenes = IAppHost.GetRequiredService<SceneService>();
        _blobs = IAppHost.GetRequiredService<ISceneBlobStorageService>();
        _displayTopology = IAppHost.TryGetService<IDisplayTopologyService>();
        _monitorBindings = IAppHost.TryGetService<IMonitorSceneBindingService>();
        _logger = IAppHost.GetRequiredService<ILogger<SceneManagerPage>>();
        _diagnostics = IAppHost.GetRequiredService<DiagnosticService>();
        _lockScreenReplacement = IAppHost.GetRequiredService<LockScreenReplacementService>();
        _importQueue = IAppHost.GetRequiredService<ScenePackageImportQueue>();
        _wallpaperEngineImport = IAppHost.GetRequiredService<WallpaperEngineImportService>();
        ViewModel = IAppHost.GetRequiredService<SceneManagerViewModel>();
        InitializeComponent();
        SecondaryViewShutdown.RegisterCleanup(this, ReleaseManagerView);
        _listMotion = new SceneListMotionController(ScenesRepeater);
        NavigationCacheMode = NavigationCacheMode.Enabled;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void ReleaseManagerView()
    {
        DetachView();
        Bindings.StopTracking();
        UnloadObject(LibraryNavigation);
    }

    private async void OnLoaded(object sender, RoutedEventArgs args)
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        var trackColdStart = StartupTelemetry.TryMarkPageLoaded(nameof(SceneManagerPage));
        _window = Window.Current;
        _dispatcher = _window.CoreWindow.Dispatcher;
        var lifetime = new CancellationTokenSource();
        _refreshCancellation = lifetime;
        _lastLockScreenEnabled = null;
        _navigation = SystemNavigationManager.GetForCurrentView();
        _navigation.AppViewBackButtonVisibility = AppViewBackButtonVisibility.Collapsed;
        _navigation.BackRequested += OnBackRequested;
        _drawerCallback = WallpaperEngineDrawerHost.RegisterPropertyChangedCallback(
            DrawerHost.IsDrawerOpenProperty, OnDrawerVisibilityChanged);
        _window.Closed += OnWindowClosed;

        _window.Activated += OnWindowActivated;
        _window.CoreWindow.KeyDown += OnKeyDown;
        _scenes.SceneSaved += OnSceneServiceChanged;
        _scenes.ActiveSceneChanged += OnSceneServiceChanged;
        if (_displayTopology != null)
        {
            _displayTopology.TopologyChanged += OnDisplayTopologyChanged;
        }

        if (_monitorBindings != null)
        {
            _monitorBindings.BindingsChanged += OnMonitorBindingsChanged;
            _monitorBindings.ProfilesChanged += OnMonitorProfilesChanged;
        }

        _importQueue.PendingChanged += OnPendingImportsChanged;
        _listMotion.Attach(_dispatcher);

        _displayTopology?.Refresh();
        ViewModel.RefreshMonitors();
        UpdateRightToolbarMinWidth();
        _ = RefreshLockScreenStatusAsync();
        await RefreshScenesAsync(showErrors: true, showEnumerationSkeleton: false, trackColdStart: trackColdStart);
        await OnViewAsync(() =>
        {
            if (_refreshCancellation != lifetime) return;
            _ = ProcessPendingImportsAsync();
            QueuePreviewCapture();
        });
    }

    private void OnUnloaded(object sender, RoutedEventArgs args) => DetachView();

    private void OnWindowClosed(object sender, CoreWindowEventArgs args) => DetachView();

    private void DetachView()
    {
        if (!_loaded)
        {
            return;
        }

        _loaded = false;
        _refreshCancellation?.Cancel();
        _refreshCancellation?.Dispose();
        _refreshCancellation = null;
        ViewModel.CancelRefresh();
        _previewCancellation?.Cancel();
        _previewCancellation = null;
        _failedPreviews.Clear();
        _listMotion.Detach();
        _navigation!.BackRequested -= OnBackRequested;
        _navigation = null;
        WallpaperEngineDrawerHost.UnregisterPropertyChangedCallback(DrawerHost.IsDrawerOpenProperty, _drawerCallback);
        WallpaperEngineDrawerHost.IsDrawerOpen = false;
        WallpaperEngineDrawerHost.DrawerContent = null;
        _pendingWallpaperImport = null;
        if (_wallpaperEngineImportCancellation != null)
        {
            _wallpaperEngineImportCancellation.Cancel();
            _wallpaperEngineImportCancellation = null;
            ViewModel.IsBusy = false;
        }

        _importQueue.PendingChanged -= OnPendingImportsChanged;
        _scenes.SceneSaved -= OnSceneServiceChanged;
        _scenes.ActiveSceneChanged -= OnSceneServiceChanged;
        if (_displayTopology != null)
        {
            _displayTopology.TopologyChanged -= OnDisplayTopologyChanged;
        }

        if (_monitorBindings != null)
        {
            _monitorBindings.BindingsChanged -= OnMonitorBindingsChanged;
            _monitorBindings.ProfilesChanged -= OnMonitorProfilesChanged;
        }

        CloseMonitorPanel();
        if (_window != null)
        {
            _window.Closed -= OnWindowClosed;
            _window.Activated -= OnWindowActivated;
            _window.CoreWindow.KeyDown -= OnKeyDown;
            _window = null;
        }

        _dispatcher = null;
    }

    private async void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState != CoreWindowActivationState.Deactivated)
        {
            _displayTopology?.Refresh();
            ViewModel.RefreshMonitors();
            await RefreshLockScreenStatusAsync();
        }
    }

    private void OnKeyDown(CoreWindow sender, KeyEventArgs args)
    {
        if (!_loaded)
        {
            return;
        }

        if (args.VirtualKey == VirtualKey.Escape && ViewModel.IsMonitorPanelOpen)
        {
            args.Handled = true;
            CloseMonitorPanel();
            return;
        }

        if (args.VirtualKey == VirtualKey.F5)
        {
            args.Handled = true;
            _ = ReloadScenesAsync();
        }
    }

    private async Task RefreshLockScreenStatusAsync()
    {
        var request = ++_lockScreenStatusRequest;
        try
        {
            var isEnabled = await _lockScreenReplacement.IsEnabledAsync();
            await OnViewAsync(() =>
            {
                if (request == _lockScreenStatusRequest && _lastLockScreenEnabled != isEnabled)
                {
                    _lastLockScreenEnabled = isEnabled;
                    LockScreenReplacementInfoBar.IsOpen = !isEnabled;
                }
            });
        }
        catch (Exception exception)
        {
            if (FutariNoLaunchMonitor.IsUntrustedMountPoint(exception))
            {
                FutariNoLaunchMonitor.ReportCurrentFailure(exception);
                return;
            }

            await OnViewAsync(() =>
            {
                if (request == _lockScreenStatusRequest)
                {
                    ShowMessage("无法读取系统锁屏设置", exception.Message);
                }
            });
        }
    }

    private async void OnSceneServiceChanged(object? sender, SceneChangedEventArgs args)
    {
        if (_refreshCancellation is not { } lifetime) return;
        Task? refresh = null;
        await OnViewAsync(() =>
        {
            if (lifetime != _refreshCancellation || _wallpaperEngineImportCancellation != null || _suppressServiceChangeRefresh)
            {
                return;
            }

            if (args.IsActivationOnly)
            {
                ViewModel.RefreshMonitors();
                return;
            }

            refresh = RefreshScenesAsync(showErrors: false, showEnumerationSkeleton: false);
        });
        if (refresh == null) return;
        await refresh;
        await OnViewAsync(() =>
        {
            if (_refreshCancellation == lifetime) QueuePreviewCapture();
        });
    }

    private void QueuePreviewCapture()
    {
        if (!_loaded || _previewCancellation != null || ViewModel.IsBusy || _processingImportQueue)
        {
            return;
        }

        var request = _scenes.GetPendingPreviews().FirstOrDefault(item => !_failedPreviews.Contains(item));
        if (request == default)
        {
            return;
        }

        _previewCancellation = new CancellationTokenSource();
        _ = CapturePreviewAsync(Dispatcher, request, _previewCancellation);
    }

    private async Task CapturePreviewAsync(
        CoreDispatcher dispatcher,
        SceneService.PreviewRequest request,
        CancellationTokenSource cancellation)
    {
        var token = cancellation.Token;
        var attempted = false;
        var published = false;
        try
        {
            // 让新建场景的导航和列表布局先完成，每次低优先级调度只渲染一个场景。
            Task<SceneScreenshotCapture.CapturedPngResult>? capture = null;
            await dispatcher.RunAsync(CoreDispatcherPriority.Low, () =>
            {
                if (token.IsCancellationRequested || ViewModel.IsBusy || _processingImportQueue
                    || !_scenes.IsPreviewCurrent(request))
                {
                    return;
                }

                attempted = true;
                var scene = _scenes.Load(request.SceneId);
                if (string.IsNullOrWhiteSpace(scene.PreviewImageBlobId))
                {
                    capture = SceneScreenshotCapture.Capture16By9PngAsync(scene, null, CaptureHost, _blobs, token);
                }
            });

            if (capture != null)
            {
                var result = await capture;
                published = await _scenes.PublishPreviewAsync(request, result.PngBytes, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            attempted = true;
            _logger.LogWarning(error, "无法生成场景预览图：{SceneId}", request.SceneId);
        }
        finally
        {
            await OnViewAsync(() =>
            {
                if (_previewCancellation != cancellation)
                {
                    return;
                }

                _previewCancellation = null;
                if (published)
                {
                    ViewModel.RefreshPreview(request.SceneId);
                }
                else if (attempted && _scenes.IsPreviewCurrent(request))
                {
                    // 保留磁盘标记，下一次加载页面再重试同一版本。
                    _failedPreviews.Add(request);
                }

                QueuePreviewCapture();
            });
            cancellation.Dispose();
        }
    }

    private async Task OnViewAsync(Action action)
    {
        var window = _window;
        var dispatcher = _dispatcher;
        if (!_loaded || window == null || dispatcher == null)
        {
            return;
        }

        try
        {
            if (dispatcher.HasThreadAccess)
            {
                action();
            }
            else
            {
                await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                {
                    if (_loaded && ReferenceEquals(_window, window))
                    {
                        action();
                    }
                });
            }
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "无法切回 UI 线程刷新场景管理器");
        }
    }

    private async Task RefreshScenesAsync(
        bool showErrors,
        bool showEnumerationSkeleton,
        bool trackColdStart = false)
    {
        var token = _refreshCancellation?.Token ?? CancellationToken.None;
        var hadCardsBeforeRefresh = ViewModel.FilteredScenes.Count > 0 && !showEnumerationSkeleton;
        try
        {
            using (trackColdStart ? StartupTelemetry.BeginStage(StartupTelemetry.StageEditorScenesRefresh, "Refresh scenes list") : default)
            {
                await ViewModel.RefreshScenesAsync(OnViewAsync, showEnumerationSkeleton, token);
            }

            await OnViewAsync(() =>
            {
                if (token.IsCancellationRequested)
                {
                    return;
                }

                if (trackColdStart)
                {
                    StartupTelemetry.SetData("startup.editor.scene_count", ViewModel.FilteredScenes.Count);
                    StartupTelemetry.SetData("startup.editor.load_error_count", _scenes.LoadErrors.Count);
                }

                if (hadCardsBeforeRefresh)
                {
                    _listMotion.QueueRealizedCardsEntrance();
                }

                if (showErrors && _scenes.LoadErrors.Count > 0)
                {
                    ShowMessage("部分场景未能加载", string.Join(Environment.NewLine, _scenes.LoadErrors), InfoBarSeverity.Warning);
                }
            });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            await OnViewAsync(() => ShowError(exception));
        }
        finally
        {
            if (trackColdStart)
            {
                StartupTelemetry.Complete(
                    StartupTelemetry.OutcomeOk,
                    Sentry.SpanStatus.Ok,
                    logger: IAppHost.TryGetService<ILogger<App>>());
            }
        }
    }

    private async Task ReloadScenesAsync()
    {
        try
        {
            _suppressServiceChangeRefresh = true;
            try
            {
                _scenes.Reload();
            }
            finally
            {
                _suppressServiceChangeRefresh = false;
            }

            await RefreshScenesAsync(showErrors: true, showEnumerationSkeleton: true);
            await OnViewAsync(QueuePreviewCapture);
        }
        catch (Exception exception)
        {
            await OnViewAsync(() => ShowError(exception));
        }
    }

    private async void OnCreateSceneClick(object sender, RoutedEventArgs args)
    {
        try
        {
            if (await AskNameAsync("新建场景", "新场景") is { } name && _loaded)
            {
                var created = ViewModel.CreateScene(name);
                Frame.Navigate(typeof(SceneEditorPage), created.SceneId);
            }
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private void OnDrawerVisibilityChanged(DependencyObject sender, DependencyProperty property)
    {
        UpdateBackButtonVisibility();
    }

    private void UpdateBackButtonVisibility()
    {
        if (_navigation != null)
        {
            _navigation.AppViewBackButtonVisibility =
                WallpaperEngineDrawerHost.IsDrawerOpen || ViewModel.IsMonitorPanelOpen
                    ? AppViewBackButtonVisibility.Visible
                    : AppViewBackButtonVisibility.Collapsed;
        }
    }

    private void OnBackRequested(object? sender, BackRequestedEventArgs args)
    {
        if (args.Handled)
        {
            return;
        }

        if (ViewModel.IsMonitorPanelOpen)
        {
            args.Handled = true;
            CloseMonitorPanel();
            return;
        }

        if (WallpaperEngineDrawerHost.IsDrawerOpen)
        {
            args.Handled = true;
            WallpaperEngineDrawerHost.IsDrawerOpen = false;
        }
    }

    private void OnWallpaperEngineImportClick(object sender, RoutedEventArgs args) => OpenWallpaperEngineDrawer();

    private void OpenWallpaperEngineDrawer()
    {
        if (ViewModel.IsBusy || !_loaded || _pendingWallpaperImport != null)
        {
            return;
        }

        var drawer = (WallpaperEngineImportDrawer)((DataTemplate)Resources["WallpaperEngineImportDrawerTemplate"]).LoadContent();
        drawer.ImportRequested += OnWallpaperEngineImportRequested;
        drawer.CloseRequested += OnWallpaperEngineDrawerCloseRequested;
        drawer.Width = Math.Min(drawer.MaxWidth, ActualWidth);
        WallpaperEngineDrawerHost.DrawerContent = drawer;
        WallpaperEngineDrawerHost.IsDrawerOpen = true;
    }

    private void OnWallpaperEngineDrawerSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (WallpaperEngineDrawerHost.DrawerContent is WallpaperEngineImportDrawer drawer)
        {
            drawer.Width = Math.Min(drawer.MaxWidth, args.NewSize.Width);
        }

        if (ViewModel.IsMonitorPanelOpen)
        {
            MonitorSelector.Width = Math.Max(320, Math.Min(MonitorSelector.MaxWidth, Math.Max(320, args.NewSize.Width - 32)));
            MonitorSelector.UpdateTopologyLayout();
        }
    }

    private void OnWallpaperEngineDrawerCloseRequested(object? sender, EventArgs args) =>
        WallpaperEngineDrawerHost.IsDrawerOpen = false;

    private void OnWallpaperEngineImportRequested(object? sender, WallpaperEngineImportRequestedEventArgs args)
    {
        _pendingWallpaperImport = args;
        WallpaperEngineDrawerHost.IsDrawerOpen = false;
    }

    private async void OnWallpaperEngineDrawerClosed(object? sender, EventArgs args)
    {
        WallpaperEngineDrawerHost.DrawerContent = null;
        var request = _pendingWallpaperImport;
        _pendingWallpaperImport = null;
        if (_loaded && request != null && !ViewModel.IsBusy)
        {
            await ImportWallpaperEngineItemsAsync(request.Items, request.AddDefaultComponents);
        }

        await OnViewAsync(() => _ = ProcessPendingImportsAsync());
    }

    private async Task ImportWallpaperEngineItemsAsync(
        IReadOnlyList<WallpaperEngineLibraryItem> items,
        bool addDefaultComponents)
    {
        var dispatcher = Dispatcher;
        using var cancellation = new CancellationTokenSource();
        _wallpaperEngineImportCancellation = cancellation;
        ViewModel.IsBusy = true;
        var failures = new List<string>();
        var progress = (UpdateDownloadProgressContent)((DataTemplate)Resources["ImportProgressTemplate"]).LoadContent();
        var toast = ShowProgressToast("正在读取 Wallpaper Engine 项目…");
        toast.Content = progress;
        try
        {
            for (var index = 0; index < items.Count; index++)
            {
                cancellation.Token.ThrowIfCancellationRequested();
                var item = items[index];
                Task ReportAsync(string stage) => OnViewAsync(() =>
                {
                    if (toast.IsOpen)
                    {
                        toast.Message = $"{stage}（{index + 1}/{items.Count}） {item.Name}";
                        progress.IsIndeterminate = items.Count == 1;
                        progress.ProgressPercentage = 100d * index / items.Count;
                    }
                });

                try
                {
                    await ReportAsync(item.Kind == WallpaperEngineContentKind.Video ? "正在复制视频" : "正在打包网页");
                    await _wallpaperEngineImport.ImportAsync(item, addDefaultComponents, dispatcher, cancellation.Token,
                        () => ReportAsync("正在保存场景"));
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    failures.Add($"{item.Name}：{error.Message}");
                }
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            await OnViewAsync(() =>
            {
                toast.Close();
                if (_wallpaperEngineImportCancellation == cancellation)
                {
                    ViewModel.IsBusy = false;
                    _wallpaperEngineImportCancellation = null;
                }
            });
        }

        if (!cancellation.IsCancellationRequested && _loaded)
        {
            await RefreshScenesAsync(showErrors: false, showEnumerationSkeleton: false);
        }

        await OnViewAsync(() =>
        {
            if (cancellation.IsCancellationRequested)
            {
                return;
            }

            QueuePreviewCapture();
            var imported = items.Count - failures.Count;
            if (imported > 0)
            {
                this.ShowSuccessToast($"已导入 {imported} 个 Wallpaper Engine 壁纸场景");
            }

            if (failures.Count > 0)
            {
                ShowMessage(imported == 0 ? "无法导入 Wallpaper Engine 壁纸" : "部分 Wallpaper Engine 壁纸未能导入",
                    string.Join(Environment.NewLine, failures), imported == 0 ? InfoBarSeverity.Error : InfoBarSeverity.Warning);
            }
        });
    }

    private async void OnImportSceneClick(object sender, RoutedEventArgs args)
    {
        if (ViewModel.IsBusy)
        {
            return;
        }

        try
        {
            var picker = new FileOpenPicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary
            };
            picker.FileTypeFilter.Add(".omls");

            var file = await picker.PickSingleFileAsync();
            if (file == null || !_loaded)
            {
                return;
            }

            ToastMessage? progressToast = null;
            ViewModel.IsBusy = true;
            try
            {
                progressToast = ShowProgressToast("正在导入场景…");
                await using var stream = await file.OpenStreamForReadAsync();
                var imported = await ViewModel.ImportSceneAsync(stream);
                progressToast.Close();
                if (_loaded)
                {
                    this.ShowSuccessToast($"已导入场景：{imported.Name}");
                }
            }
            finally
            {
                progressToast?.Close();
                ViewModel.IsBusy = false;
                if (_loaded)
                {
                    _ = ProcessPendingImportsAsync();
                }
            }
        }
        catch (Exception exception)
        {
            if (_loaded)
            {
                ShowError(exception);
            }
        }
    }

    private void OnPageDragOver(object sender, DragEventArgs args)
    {
        if (!args.DataView.Contains(StandardDataFormats.StorageItems))
        {
            return;
        }

        var canImport = _loaded && !ViewModel.IsBusy;
        args.AcceptedOperation = canImport ? DataPackageOperation.Copy : DataPackageOperation.None;
        if (canImport)
        {
            args.DragUIOverride.Caption = "导入场景";
            args.DragUIOverride.IsCaptionVisible = true;
            args.DragUIOverride.IsGlyphVisible = true;
        }

        args.Handled = true;
    }

    private async void OnPageDrop(object sender, DragEventArgs args)
    {
        if (!args.DataView.Contains(StandardDataFormats.StorageItems))
        {
            return;
        }

        args.Handled = true;
        args.AcceptedOperation = DataPackageOperation.None;
        if (!_loaded || ViewModel.IsBusy || _window is not { } window)
        {
            return;
        }

        IReadOnlyList<IStorageItem>? droppedItems = null;
        var deferral = args.GetDeferral();
        try
        {
            args.AcceptedOperation = DataPackageOperation.Copy;
            droppedItems = await args.DataView.GetStorageItemsAsync();
        }
        catch (Exception exception)
        {
            if (_loaded)
            {
                ShowError(exception);
            }
        }
        finally
        {
            deferral.Complete();
        }

        if (droppedItems is { Count: > 0 } && _loaded && ReferenceEquals(_window, window))
        {
            _importQueue.Enqueue(window, droppedItems);
        }
    }

    private async void OnPendingImportsChanged(object? sender, Window window)
    {
        await OnViewAsync(() =>
        {
            if (ReferenceEquals(window, _window))
            {
                _ = ProcessPendingImportsAsync();
            }
        });
    }

    private async Task ProcessPendingImportsAsync()
    {
        if (!_loaded || _window == null || _processingImportQueue || ViewModel.IsBusy
            || WallpaperEngineDrawerHost.IsDrawerOpen || _pendingWallpaperImport != null)
        {
            return;
        }

        _processingImportQueue = true;
        try
        {
            while (_loaded && _window is { } window && !ViewModel.IsBusy && _importQueue.HasPending(window))
            {
                IReadOnlyList<IStorageItem> supported;
                List<string> unsupportedNames;
                ContentDialogResult dialogResult;
                var candidates = new List<ScenePackageImportCandidate<StorageFile>>();

                await _dialogGate.WaitAsync();
                try
                {
                    if (!_loaded || !ReferenceEquals(_window, window) || ViewModel.IsBusy)
                    {
                        break;
                    }

                    if (!_importQueue.TryDequeue(window, out var batch))
                    {
                        continue;
                    }

                    (supported, unsupportedNames) = ScenePackageImport.PartitionItems(
                        batch,
                        static item => item is StorageFile,
                        static item => item.Name);

                    if (unsupportedNames.Count > 0)
                    {
                        var title = supported.Count == 0 ? "不支持的文件" : "已跳过不支持的文件";
                        ShowMessage(title, $"仅支持导入 .omls 场景包：{string.Join("、", unsupportedNames)}", InfoBarSeverity.Warning);
                    }

                    if (supported.Count == 0)
                    {
                        continue;
                    }

                    foreach (var file in supported.Cast<StorageFile>())
                    {
                        ScenePackageMetadata? metadata = null;
                        try
                        {
                            await using var stream = await file.OpenStreamForReadAsync();
                            metadata = await ScenePackageImport.TryReadMetadataAsync(stream);
                        }
                        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                        {
                            metadata = null;
                        }

                        candidates.Add(new ScenePackageImportCandidate<StorageFile>(file, file.Name, metadata));
                    }

                    if (!_loaded || !ReferenceEquals(_window, window))
                    {
                        break;
                    }

                    var (message, detail) = ScenePackageImport.FormatConfirmationPrompt(candidates);
                    ViewModel.DialogMessage = message;
                    ViewModel.DialogDetail = detail;
                    PrepareDialog(ImportSceneDialog);
                    dialogResult = await ImportSceneDialog.ShowAsync();
                }
                finally
                {
                    _dialogGate.Release();
                }

                if (dialogResult != ContentDialogResult.Primary || !_loaded || !ReferenceEquals(_window, window))
                {
                    continue;
                }

                await ImportPackageCandidatesAsync(candidates);
            }
        }
        catch (Exception exception)
        {
            if (_loaded)
            {
                ShowError(exception);
            }
        }
        finally
        {
            _processingImportQueue = false;
            await OnViewAsync(() =>
            {
                QueuePreviewCapture();
                if (ViewModel.IsBusy || _window == null)
                {
                    return;
                }

                if (_importQueue.HasPending(_window))
                {
                    _ = ProcessPendingImportsAsync();
                }
                else if (_pendingOobeAction != OobeAction.Explore)
                {
                    TryAction(RunPendingOobeAction);
                }
            });
        }
    }

    private async Task ImportPackageCandidatesAsync(IReadOnlyList<ScenePackageImportCandidate<StorageFile>> candidates)
    {
        if (!_loaded || candidates.Count == 0)
        {
            return;
        }

        var imported = new List<SceneSettings>(candidates.Count);
        var failures = new List<(string FileName, Exception Error)>();

        ToastMessage? progressToast = null;
        ViewModel.IsBusy = true;
        try
        {
            progressToast = ShowProgressToast(candidates.Count > 1
                ? $"正在导入 {candidates.Count} 个场景…"
                : "正在导入场景…");
            foreach (var candidate in candidates)
            {
                if (!_loaded)
                {
                    return;
                }

                try
                {
                    await using var stream = await candidate.File.OpenStreamForReadAsync();
                    imported.Add(await ViewModel.ImportSceneAsync(stream));
                }
                catch (Exception exception)
                {
                    failures.Add((candidate.FileName, exception));
                }
            }
        }
        finally
        {
            progressToast?.Close();
            ViewModel.IsBusy = false;
        }

        if (!_loaded)
        {
            return;
        }

        if (imported.Count == 1)
        {
            this.ShowSuccessToast($"已导入场景：{imported[0].Name}");
        }
        else if (imported.Count > 1)
        {
            this.ShowSuccessToast($"已导入 {imported.Count} 个场景");
        }

        if (failures.Count == 1 && imported.Count == 0)
        {
            ShowError(failures[0].Error);
        }
        else if (failures.Count > 0)
        {
            var details = string.Join(Environment.NewLine, failures.Select(failure => $"{failure.FileName}：{failure.Error.Message}"));
            ShowMessage("部分场景未能导入", details, InfoBarSeverity.Error);
        }
    }

    private async void OnOpenScenesFolderClick(object sender, RoutedEventArgs args)
    {
        try
        {
            var folder = await StorageFolder.GetFolderFromPathAsync(_scenes.ScenesPath);
            if (!await Launcher.LaunchFolderAsync(folder))
            {
                ShowMessage("无法打开场景文件夹", folder.Path);
            }
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private void OnPreviewActiveSceneClick(object sender, RoutedEventArgs args) =>
        TryAction(() => Frame.Navigate(typeof(ScenePreviewPage), null, new Windows.UI.Xaml.Media.Animation.SuppressNavigationTransitionInfo()));

    private async void OnSponsorClick(object sender, RoutedEventArgs args) =>
        await OpenExternalUriAsync(SponsorUri, "无法打开支持开发者页面");

    private async void OnReportBugClick(object sender, RoutedEventArgs args) =>
        await OpenExternalUriAsync(_diagnostics.BuildBugReportUri(), "无法打开 Bug 反馈页面");

    private async void OnFeatureRequestClick(object sender, RoutedEventArgs args) =>
        await OpenExternalUriAsync(DiagnosticService.FeatureRequestUri, "无法打开功能请求页面");

    private async void OnOtherIssuesClick(object sender, RoutedEventArgs args) =>
        await OpenExternalUriAsync(DiagnosticService.DiscussionsUri, "无法打开讨论区页面");

    private async void OnQqGroupClick(object sender, RoutedEventArgs args) =>
        await OpenExternalUriAsync(QqGroupUri, "无法打开 QQ 群链接");

    private async void OnOpenDiscussionsClick(object sender, RoutedEventArgs args) => await OpenShowcaseAsync();

    private Task OpenShowcaseAsync() => OpenExternalUriAsync(DiscussionsShowcaseUri, "无法打开讨论区页面");

    private async Task OpenExternalUriAsync(Uri uri, string failureTitle)
    {
        try
        {
            if (!await Launcher.LaunchUriAsync(uri) && _loaded)
            {
                ShowMessage(failureTitle, uri.AbsoluteUri);
            }
        }
        catch (Exception exception)
        {
            if (_loaded)
            {
                ShowError(exception);
            }
        }
    }

    private void OnSettingsClick(object sender, RoutedEventArgs args) =>
        TryAction(() => Frame.Navigate(typeof(ApplicationSettingsPage)));

    private void OnCardActivated(object? sender, SceneCardItem item) =>
        TryAction(() => ViewModel.SetActive(item.Id));

    private void OnCardEditRequested(object? sender, SceneCardItem item) =>
        TryAction(() => Frame.Navigate(typeof(SceneEditorPage), item.Id));

    private void OnCardPreviewRequested(object? sender, SceneCardItem item) =>
        TryAction(() => Frame.Navigate(typeof(ScenePreviewPage), item.Id, new Windows.UI.Xaml.Media.Animation.SuppressNavigationTransitionInfo()));

    private async void OnCardDesktopRequested(object? sender, SceneCardItem item)
    {
        try
        {
            _scenes.FlushPending();
            if (_scenes.GetSaveError(item.Id) is { } error) throw error;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35));
            var message = await IAppHost.GetRequiredService<IDesktopHostRpc>()
                .OpenDesktopAsync(item.Id, timeout.Token).ConfigureAwait(false);
            if (message != null) await OnViewAsync(() => ShowMessage("无法打开桌面窗口", message));
        }
        catch (Exception error)
        {
            await OnViewAsync(() => ShowError(error));
        }
    }

    private async void OnCardExportRequested(object? sender, SceneCardItem item)
    {
        if (ViewModel.IsBusy)
        {
            return;
        }

        try
        {
            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                SuggestedFileName = SanitizeFileName(item.Name)
            };
            picker.FileTypeChoices.Add("OhMyLockScreen 场景包", [".omls"]);
            picker.DefaultFileExtension = ".omls";

            var file = await picker.PickSaveFileAsync();
            if (file == null || !_loaded)
            {
                return;
            }

            ToastMessage? progressToast = null;
            ViewModel.IsBusy = true;
            try
            {
                progressToast = ShowProgressToast("正在导出场景…");
                CachedFileManager.DeferUpdates(file);
                await using (var stream = await file.OpenStreamForWriteAsync())
                {
                    if (stream.CanSeek)
                    {
                        stream.SetLength(0);
                    }

                    await ViewModel.ExportSceneAsync(item.Id, stream);
                    await stream.FlushAsync();
                }

                var status = await CachedFileManager.CompleteUpdatesAsync(file);
                if (status is not (FileUpdateStatus.Complete or FileUpdateStatus.CompleteAndRenamed))
                {
                    throw new IOException($"导出场景文件未能完成保存（{status}）。");
                }

                progressToast.Close();
                if (_loaded)
                {
                    ShowExportSuccessToast(file);
                }
            }
            finally
            {
                progressToast?.Close();
                ViewModel.IsBusy = false;
                if (_loaded)
                {
                    _ = ProcessPendingImportsAsync();
                }
            }
        }
        catch (Exception exception)
        {
            if (_loaded)
            {
                ShowError(exception);
            }
        }
    }

    private void ShowExportSuccessToast(StorageFile file)
    {
        var actionButton = (Button)((DataTemplate)Resources["RevealExportedFileButtonTemplate"]).LoadContent();
        var discussionsLink = (HyperlinkButton)((DataTemplate)Resources["ExportedDiscussionsLinkTemplate"]).LoadContent();
        var toast = new ToastMessage($"已导出场景：{file.Name}。不妨分享到讨论区让更多人看到你的作品")
        {
            Severity = InfoBarSeverity.Success,
            ActionContent = actionButton,
            Content = discussionsLink
        };
        actionButton.Tag = new ExportedFileToastContext(file, toast);
        this.ShowToast(toast);
    }

    private async void OnRevealExportedFileClick(object sender, RoutedEventArgs args)
    {
        if (sender is not Button { Tag: ExportedFileToastContext context } button || !button.IsEnabled)
        {
            return;
        }

        button.IsEnabled = false;
        try
        {
            if (await RevealExportedFileAsync(context.File))
            {
                context.Toast.Close();
            }
            else if (_loaded)
            {
                ShowMessage(
                    "无法在文件资源管理器中显示文件",
                    string.IsNullOrWhiteSpace(context.File.Path) ? context.File.Name : context.File.Path);
            }
        }
        catch (Exception exception)
        {
            if (_loaded)
            {
                ShowError(exception);
            }
        }
        finally
        {
            if (context.Toast.IsOpen)
            {
                button.IsEnabled = true;
            }
        }
    }

    private static async Task<bool> RevealExportedFileAsync(StorageFile file)
    {
        var options = new FolderLauncherOptions();
        options.ItemsToSelect.Add(file);

        // LaunchFolderPathAsync 无需目标目录权限，可直接配合选择器返回的 StorageFile 高亮定位文件。
        if (!string.IsNullOrWhiteSpace(file.Path) && Path.GetDirectoryName(file.Path) is { Length: > 0 } folderPath)
        {
            return await Launcher.LaunchFolderPathAsync(folderPath, options);
        }

        if (await file.GetParentAsync() is { } folder)
        {
            return await Launcher.LaunchFolderAsync(folder, options);
        }

        return false;
    }

    private sealed record ExportedFileToastContext(StorageFile File, ToastMessage Toast);

    private void OnCardDuplicateRequested(object? sender, SceneCardItem item) =>
        TryAction(() =>
        {
            var copy = ViewModel.DuplicateScene(item.Id);
            this.ShowSuccessToast($"已复制场景：{copy.Name}");
        });

    private async void OnCardOpenFolderRequested(object? sender, SceneCardItem item)
    {
        try
        {
            var directory = _scenes.GetSceneDirectory(item.Id);
            var folder = await StorageFolder.GetFolderFromPathAsync(directory);
            if (!await Launcher.LaunchFolderAsync(folder))
            {
                ShowMessage("无法打开场景文件夹", folder.Path);
            }
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async void OnCardRenameRequested(object? sender, SceneCardItem item)
    {
        try
        {
            var name = await AskNameAsync("重命名场景", item.Name);
            if (name != null && _loaded)
            {
                ViewModel.RenameScene(item.Id, name);
            }
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async void OnCardDeleteRequested(object? sender, SceneCardItem item)
    {
        if (!item.CanDelete)
        {
            return;
        }

        try
        {
            await _dialogGate.WaitAsync();
            try
            {
                if (!_loaded)
                {
                    return;
                }

                var secondaryLabels = ViewModel.GetSecondaryMonitorLabelsUsingScene(item.Id);
                ViewModel.DialogMessage = secondaryLabels.Count > 0
                    ? $"将删除“{item.Name}”及其专有资源（将同时解除其在{string.Join("、", secondaryLabels)}上的绑定）。此操作无法撤销。"
                    : $"将删除“{item.Name}”及其专有资源。此操作无法撤销。";
                PrepareDialog(DeleteSceneDialog);
                if (await DeleteSceneDialog.ShowAsync() == ContentDialogResult.Primary && _loaded)
                {
                    ViewModel.DeleteScene(item.Id);
                }
            }
            finally
            {
                _dialogGate.Release();
            }
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task<string?> AskNameAsync(string title, string initial)
    {
        await _dialogGate.WaitAsync();
        try
        {
            if (!_loaded)
            {
                return null;
            }

            ViewModel.DialogTitle = title;
            ViewModel.DialogName = initial;
            ViewModel.DialogNameError = "";
            PrepareDialog(NameDialog);
            return await NameDialog.ShowAsync() == ContentDialogResult.Primary ? ViewModel.DialogName.Trim() : null;
        }
        finally
        {
            _dialogGate.Release();
        }
    }

    private void OnNameDialogPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (!string.IsNullOrWhiteSpace(ViewModel.DialogName))
        {
            return;
        }

        args.Cancel = true;
        ViewModel.DialogNameError = "名称不能为空";
    }

    private void PrepareDialog(ContentDialog dialog)
    {
        dialog.DataContext = ViewModel;
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362))
        {
            dialog.XamlRoot = PageRoot.XamlRoot;
        }
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray()).Trim();
        return string.IsNullOrEmpty(cleaned) ? "场景" : cleaned;
    }

    private void TryAction(Action action)
    {
        try
        {
            action();
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private void ShowError(Exception exception) => this.ShowErrorToast("操作未完成", exception);

    private ToastMessage ShowProgressToast(string message) =>
        this.ShowToastRef(new ToastMessage(message)
        {
            AutoClose = false,
            CanUserClose = false
        });

    private ToastMessage ShowMessage(string title, string message, InfoBarSeverity severity = InfoBarSeverity.Error) =>
        this.ShowToastRef(new ToastMessage(title, message)
        {
            Severity = severity,
            AutoClose = false
        });
}
