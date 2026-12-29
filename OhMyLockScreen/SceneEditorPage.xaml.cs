using Microsoft.UI.Xaml.Controls;
using System.ComponentModel;
using System.Diagnostics;
using OhMyLockScreen.Abstractions.Services.Mcp;
using OhMyLockScreen.Controls.Editor;
using OhMyLockScreen.Models.Features.Layout;
using OhMyLockScreen.Models.Scene;
using OhMyLockScreen.Services.Mcp;
using OhMyLockScreen.Services.Scene;
using OhMyLockScreen.Services.Features.Appearance;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Services;
using OhMyLockScreen.Core;
using OhMyLockScreen.Shared.Abstractions.Models.FeatureHost;
using OhMyLockScreen.Shared.Abstractions.Controls;
using OhMyLockScreen.Shared.Abstractions.Services.FeatureHost;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using OhMyLockScreen.Shared.Abstractions.Services.Sensors;
using OhMyLockScreen.Shared.Controls.Scene;
using OhMyLockScreen.Shared.Models.FeatureHost;
using OhMyLockScreen.Shared.Models.Scene;
using OhMyLockScreen.Shared.Services.FeatureHost;
using OhMyLockScreen.ViewModels;
using OhMyLockScreen.Views;
using Windows.ApplicationModel.DataTransfer;
using Windows.Devices.Input;
using Windows.Foundation;
using Windows.Storage;
using Windows.System;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;
using OhMyLockScreen.Shared.Controls.UI;
using OhMyLockScreen.Shared.Helpers.UI;
using OhMyLockScreen.Shared.Models.UI;
using OhMyLockScreen.Helpers.UI;
using TreeView = Microsoft.UI.Xaml.Controls.TreeView;
using TreeViewItemInvokedEventArgs = Microsoft.UI.Xaml.Controls.TreeViewItemInvokedEventArgs;
using TreeViewItem = Microsoft.UI.Xaml.Controls.TreeViewItem;

namespace OhMyLockScreen;

public sealed partial class SceneEditorPage : Page, Controls.Rules.IRulesetDrawerHost, Controls.Components.IWebPackageDrawerHost
{
    private SystemNavigationManager? _systemNavigation;
    private long _drawerToken;

    void Controls.Rules.IRulesetDrawerHost.OpenRulesetDrawer(Shared.Models.Ruleset.Ruleset ruleset)
    {
        var editor = (Shared.Controls.Ruleset.RulesetControl)((DataTemplate)Resources["RulesetDrawerTemplate"]).LoadContent();
        editor.Ruleset = ruleset;
        editor.Width = Math.Min(600, EditorDrawer.ActualWidth);
        EditorDrawer.DrawerContent = editor;
        EditorDrawer.ActualDrawerWidth = editor.Width;
        EditorDrawer.IsDrawerOpen = true;
    }

    void Controls.Components.IWebPackageDrawerHost.OpenWebPackageFilePickerDrawer(
        string? packageFileName,
        Services.WebView.WebPackageInspectionResult inspection,
        string? currentEntryFile,
        Action<string> onEntrySelected)
    {
        var picker = (Controls.Components.WebPackageFilePickerDrawer)((DataTemplate)Resources["WebPackageFilePickerDrawerTemplate"]).LoadContent();
        picker.Configure(packageFileName, inspection, currentEntryFile, onEntrySelected);
        picker.CloseRequested += (_, _) => EditorDrawer.IsDrawerOpen = false;
        picker.Width = Math.Min(420, EditorDrawer.ActualWidth);
        EditorDrawer.DrawerContent = picker;
        EditorDrawer.ActualDrawerWidth = picker.Width;
        EditorDrawer.IsDrawerOpen = true;
    }

    private void OnEditorDrawerSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (EditorDrawer.DrawerContent is Shared.Controls.Ruleset.RulesetControl editor)
        {
            editor.Width = Math.Min(600, args.NewSize.Width);
        }
        else if (EditorDrawer.DrawerContent is Controls.Components.WebPackageFilePickerDrawer picker)
        {
            picker.Width = Math.Min(420, args.NewSize.Width);
        }
    }

    private void OnSystemBackRequested(object? sender, BackRequestedEventArgs args)
    {
        if (args.Handled)
        {
            return;
        }

        if (EditorDrawer.IsDrawerOpen)
        {
            EditorDrawer.IsDrawerOpen = false;
            args.Handled = true;
            return;
        }

        if (Frame is { } frame && ReferenceEquals(frame.Content, this))
        {
            EndDrag();
            ClearHover();
            args.Handled = true;
            TryAction(() => DesktopNavigation.LeaveEditor(frame, _scenes));
        }
    }

    private void OnDrawerChanged(DependencyObject sender, DependencyProperty property)
    {
        if (!EditorDrawer.IsDrawerOpen)
        {
            EditorDrawer.DrawerContent = null;
        }
    }

    private readonly ISceneService _scenes;
    private readonly ISceneBlobStorageService _blobs;
    private readonly SettingsService _settings;
    private readonly IComponentsService _components;
    private readonly IFeatureService _features;
    private readonly FeatureRegistryService _featureRegistry;
    private const double LayerParallaxSettleGraceMilliseconds = 100;
    private Window? _window;
    private bool _loaded;
    private bool _restoringEditor;
    private Guid? _requestedSceneId;
    private CancellationTokenSource? _captureCts;
    private readonly SemaphoreSlim _captureGate = new(1, 1);
    private IDisposable? _mcpEditorSession;
    private IDisposable? _backdropSubscription;
    private Uri? _loadedMetadataPreviewUri;
    private readonly SceneSaveToastTracker _saveToasts = new();
    private bool _updatingInspector;
    private bool _inspectorAgain;
    private bool _selectionPending;
    private (Point Position, bool Deep)? _hoverPointer;
    private bool _hoverPending;
    private bool _renderingOutlines;
    private long _layerParallaxSettleDeadline;
    private IFeatureContainer? _featureTarget;
    private IDecoratorHost? _featureDecoratorHost;
    private TransformSettingsControl? _observedTransformControl;
    private TransformSettingsControl? _lastTransformControl;
    private ProjectedTransformDrag? _projectedDrag;
    private TransformAxisDrag? _axisDrag;
    private ScenePlane? _resizeViewportToLocal;
    private ScenePlane? _panelProjection;
    private ScenePlane? _viewportToProjectedPanel;
    private uint? _dragPointer;
    private CanvasDragMode _dragMode;
    private bool _dragChanged;
    private Point _dragStart;
    private Point _dragPanelStart;
    private GeneralTransform? _dragViewportToPanel;
    private LayoutFeatureSettings? _dragLayout;
    private TransformSettingsBase? _dragTransform;
    private BrushEditorMatrix? _resizeLinearInverse;
    private SceneTransformEditing.OriginDragState _originDragState;
    private SceneTransformEditing.RotateDragState _rotateDragState;
    private SceneTransformEditing.ScaleDragState _scaleDragState;
    private Panel? _dragPanel;
    private ComponentPresenter? _dragPresenter;
    private bool _dragPresenterHitTestVisible;
    private LayoutKind _dragKind;
    private Rect _startBounds;
    private Rect _dragVisualStartBounds;
    private Rect _layoutArea;
    private BrushEditorMatrix _dragPanelToViewport = BrushEditorMatrix.Identity;
    private IReadOnlyList<Rect> _dragSnapSiblings = [];
    private bool _canSnapResize;
    private ResizeCorner _resizeCorner;
    private (Point TopLeft, Point TopRight, Point BottomRight, Point BottomLeft)? _lastSelectionQuad;
    private SceneTreeItem? _draggedTreeItem;
    private SceneTreeItem? _pressedTreeItem;
    private SceneTreeItem? _hoveredTreeItem;
    private Pointer? _treePointer;
    private Point _treePressPoint;
    private ComponentRegisterInfo? _draggedLibraryItem;
    private readonly Dictionary<ComponentSettings, object> _pendingDropAlignments = [];
    private static readonly ComponentSettings LibraryDragPlaceholder = new();
    private const string SceneDragDataFormat = "OhMyLockScreen.SceneEditor.Drag";
    public SceneEditorViewModel ViewModel
    {
        get;
    }

    public SceneEditorPage()
    {
        _scenes = IAppHost.GetRequiredService<ISceneService>();
        _blobs = IAppHost.GetRequiredService<ISceneBlobStorageService>();
        _settings = IAppHost.GetRequiredService<SettingsService>();
        _components = IAppHost.GetRequiredService<IComponentsService>();
        _features = IAppHost.GetRequiredService<IFeatureService>();
        _featureRegistry = IAppHost.GetRequiredService<FeatureRegistryService>();
        ViewModel = IAppHost.GetRequiredService<SceneEditorViewModel>();
        InitializeComponent();
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            var template = (ControlTemplate)Resources["Windows10EditorListItemTemplate"];
            ComponentLibrary.ItemContainerStyle = new Style(typeof(ListViewItem))
            {
                BasedOn = ComponentLibrary.ItemContainerStyle,
                Setters = { new Setter(Control.TemplateProperty, template) }
            };
        }

        EditorPresenter.SuppressParallaxWithoutBackground = true;
        EditorPresenter.ShowSystemBackgroundPreview = true;
        NavigationCacheMode = NavigationCacheMode.Enabled;
        PreviewImagePicker.FileTypes = BrushImageImport.Extensions;
        PreviewImagePicker.ValidateAsync = async uri => { await SceneImageDecoder.ReadSizeAsync(uri); };
        PreviewImagePicker.PickFailed += (_, exception) => ShowError(exception);
        PreviewImagePicker.BlobPicked += (_, _) =>
        {
            _mediaImportRevision++;
            ViewModel.RefreshPreviewImageUri();
        };
        VideoPicker.FileTypes = SceneMediaImport.VideoExtensions;
        VideoPicker.PickFailed += (_, exception) => ShowError(exception);
        VideoPicker.BlobPicked += OnVideoBlobPicked;
        WallpaperPicker.FileTypes = BrushImageImport.Extensions;
        WallpaperPicker.ValidateAsync = async uri => { await SceneImageDecoder.ReadSizeAsync(uri); };
        WallpaperPicker.PickFailed += (_, exception) => ShowError(exception);
        WallpaperPicker.BlobPicked += (_, _) => _mediaImportRevision++;
        InitializePanelAnimations();
        AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, args) =>
            ActivateTransformEditor(args.OriginalSource as DependencyObject)), true);
        GotFocus += (_, args) => ActivateTransformEditor(args.OriginalSource as DependencyObject);
        SceneTree.AddHandler(UIElement.DragOverEvent, new DragEventHandler(OnTreeDragOver), true);
        SceneTree.AddHandler(UIElement.DropEvent, new DragEventHandler(OnTreeDrop), true);
        SceneTree.AddHandler(UIElement.DragLeaveEvent, new DragEventHandler(OnTreeDragLeave), true);
        SceneTree.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnTreePointerPressed), true);
        SceneTree.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnTreeKeyDown), true);
        AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(OnTreePointerMoved), true);
        AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(OnTreePointerReleased), true);
        AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler(OnTreePointerCanceled), true);
        AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(OnTreePointerCaptureLost), true);
        PointerExited += OnEditorPointerExited;
        AddHandler(UIElement.DropEvent, new DragEventHandler(OnPageDrop), true);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    protected override void OnNavigatedTo(NavigationEventArgs args)
    {
        base.OnNavigatedTo(args);
        _restoringEditor = args.NavigationMode == NavigationMode.Back;
        if (!_restoringEditor)
        {
            _requestedSceneId = args.Parameter is Guid id && id != Guid.Empty ? id : null;
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        _window = Window.Current;
        _backdropSubscription ??= DesktopBackdrop.Attach(PageBackdropLayer, _settings);
        _systemNavigation = SystemNavigationManager.GetForCurrentView();
        _systemNavigation.BackRequested += OnSystemBackRequested;
        _systemNavigation.AppViewBackButtonVisibility = AppViewBackButtonVisibility.Visible;

        _drawerToken = EditorDrawer.RegisterPropertyChangedCallback(Shared.Controls.UI.DrawerHost.IsDrawerOpenProperty, OnDrawerChanged);
        ViewModel.SelectionChanged += OnSelectionChanged;
        ViewModel.StructureChanged += OnStructureChanged;
        ViewModel.InspectorChanged += OnInspectorChanged;
        ViewModel.NodeStateChanged += OnNodeStateChanged;
        ViewModel.TransformVisualChanged += OnTransformVisualChanged;
        ViewModel.Error += OnEditorError;
        ViewModel.PropertyChanged += OnPanelViewModelPropertyChanged;
        ViewModel.PropertyChanged += OnMediaImportStateChanged;
        ViewModel.PropertyChanged += OnMetadataViewModelPropertyChanged;
        _scenes.SceneSaved += OnSceneSaved;
        _scenes.ActiveSceneChanged += OnSceneSaved;
        _scenes.SaveFailed += OnSaveFailed;
        EditorPresenter.BackgroundFailed += OnBackgroundFailed;
        EditorPresenter.LayerParallaxUpdated += OnLayerParallaxUpdated;
        SceneViewport.LayoutUpdated += OnViewportLayoutUpdated;
        _window.CoreWindow.KeyDown += OnEditorKeyDown;
        AttachViewportLifecycle();
        try
        {
            var scenes = _scenes.GetScenes();
            if (_restoringEditor && ViewModel.Scene is { } previous && scenes.Any(scene => scene.Id == previous.SceneId))
            {
                ViewModel.ResumeSceneObservation();
                RefreshInspector();
                InvalidateSelectionGeometry();
            }
            else
            {
                var targetId = _requestedSceneId.HasValue && scenes.Any(scene => scene.Id == _requestedSceneId.Value)
                    ? _requestedSceneId.Value
                    : _settings.Settings.LastEditedSceneId is { } lastEdited && scenes.Any(scene => scene.Id == lastEdited)
                        ? lastEdited
                        : _scenes.ActiveSceneId;
                ViewModel.Open(targetId);
                ShowTab(SceneEditorTab.Home);
            }

            SyncMetadataPreviewImage();
            if (_scenes.LoadErrors.Count > 0)
            {
                ShowMessage("部分场景未能加载", string.Join(Environment.NewLine, _scenes.LoadErrors), InfoBarSeverity.Warning);
            }
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }

        UpdatePanelAnimations();
        if (_restoringEditor)
        {
            _restoringEditor = false;
            SettingsButton.Focus(FocusState.Programmatic);
        }

        _mcpEditorSession?.Dispose();
        _mcpEditorSession = IAppHost.TryGetService<ISceneEditorSessionService>()?.RegisterEditor(new EditorSessionHandle(this));
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        if (!_loaded)
        {
            return;
        }

        _mcpEditorSession?.Dispose();
        _mcpEditorSession = null;
        _backdropSubscription?.Dispose();
        _backdropSubscription = null;
        CancelPreviewCapture();
        DetachViewportLifecycle();
        EndDrag();
        ClearTreePointer();
        SetHoveredTreeItem(null);
        ViewModel.PropertyChanged -= OnPanelViewModelPropertyChanged;
        ViewModel.PropertyChanged -= OnMetadataViewModelPropertyChanged;
        StopPanelAnimations();
        EditorDrawer.IsDrawerOpen = false;
        EditorDrawer.UnregisterPropertyChangedCallback(Shared.Controls.UI.DrawerHost.IsDrawerOpenProperty, _drawerToken);

        if (_systemNavigation != null)
        {
            _systemNavigation.BackRequested -= OnSystemBackRequested;
            _systemNavigation = null;
        }

        _loaded = false;
        _pendingDropAlignments.Clear();
        _mediaImportRevision++;
        PreviewImagePicker.InvalidateSelection();
        VideoPicker.InvalidateSelection();
        WallpaperPicker.InvalidateSelection();
        ViewModel.PropertyChanged -= OnMediaImportStateChanged;
        RefreshFeatureEditorTargets();
        ViewModel.SelectionChanged -= OnSelectionChanged;
        ViewModel.StructureChanged -= OnStructureChanged;
        ViewModel.InspectorChanged -= OnInspectorChanged;
        ViewModel.NodeStateChanged -= OnNodeStateChanged;
        ViewModel.TransformVisualChanged -= OnTransformVisualChanged;
        ViewModel.Error -= OnEditorError;
        _scenes.SceneSaved -= OnSceneSaved;
        _scenes.ActiveSceneChanged -= OnSceneSaved;
        _scenes.SaveFailed -= OnSaveFailed;
        EditorPresenter.BackgroundFailed -= OnBackgroundFailed;
        EditorPresenter.LayerParallaxUpdated -= OnLayerParallaxUpdated;
        SceneViewport.LayoutUpdated -= OnViewportLayoutUpdated;
        if (_window != null)
        {
            _window.CoreWindow.KeyDown -= OnEditorKeyDown;
        }

        SetOutlineRendering(false);
        _selectionPending = false;
        ClearHover();
        _layerParallaxSettleDeadline = 0;
        ViewModel.Dispose();
        _window = null;
    }

    private void OnSettingsClick(object sender, RoutedEventArgs args)
    {
        TryAction(() => Frame.Navigate(typeof(ApplicationSettingsPage)));
    }

    private void OnSelectionChanged(object? sender, EventArgs args)
    {
        _lastTransformControl = null;
        EditorDrawer.IsDrawerOpen = false;
        EndDrag();
        ClearHover();
        InvalidateSelectionGeometry();
        RefreshInspector();
    }

    private void OnStructureChanged(object? sender, EventArgs args)
    {
        ClearHover();
        if (_hoveredTreeItem != null && ViewModel.FindItem(_hoveredTreeItem.Model) == null)
        {
            SetHoveredTreeItem(null);
        }

        RefreshFeatureEditorTargets();
        InvalidateSelectionGeometry();
    }

    private void OnNodeStateChanged(object? sender, EventArgs args)
    {
        if (_dragPresenter?.Settings is { } dragged && !ViewModel.CanSelectOnCanvas(dragged))
        {
            EndDrag();
        }

        ClearHover();
        RefreshFeatureEditorTargets();
        InvalidateSelectionGeometry();
    }
    private void OnInspectorChanged(object? sender, EventArgs args)
    {
        if (_dragMode is CanvasDragMode.Origin or CanvasDragMode.Rotate or CanvasDragMode.Scale or CanvasDragMode.Axis
            && !ReferenceEquals(GetActiveTransform(), _dragTransform))
        {
            EndDrag();
        }

        RefreshInspector();
        if (!_selectionPending)
        {
            UpdateSelectionGeometry();
        }
    }
    private void OnTransformVisualChanged(object? sender, EventArgs args)
    {
        if (_dragMode is not (CanvasDragMode.Origin or CanvasDragMode.Rotate or CanvasDragMode.Scale or CanvasDragMode.Axis))
        {
            ScheduleSelectionGeometryUpdate();
        }
    }
    private void OnEditorError(object? sender, Exception error) => ShowError(error);
    private void OnBackgroundFailed(object? sender, string message) => ShowMessage("背景加载失败", message);

    private void OnLayerParallaxUpdated(object? sender, EventArgs args)
    {
        ExtendLayerParallaxSettleGrace();
        ScheduleParallaxOutlines();
    }

    private void ExtendLayerParallaxSettleGrace()
    {
        _layerParallaxSettleDeadline = Stopwatch.GetTimestamp()
            + (long)(Stopwatch.Frequency * (LayerParallaxSettleGraceMilliseconds / 1000.0));
    }

    private void ScheduleParallaxOutlines()
    {
        _selectionPending |= ViewModel.ShowSelection;
        _hoverPending |= ViewModel.ShowHover;
        SetOutlineRendering(_selectionPending || _hoverPending);
    }

    private void SetOutlineRendering(bool enabled)
    {
        if (enabled == _renderingOutlines)
        {
            return;
        }

        _renderingOutlines = enabled;
        if (enabled)
        {
            CompositionTarget.Rendering += OnOutlineRendering;
        }
        else
        {
            CompositionTarget.Rendering -= OnOutlineRendering;
        }
    }

    private void OnOutlineRendering(object? sender, object args)
    {
        if (!_loaded)
        {
            SetOutlineRendering(false);
            return;
        }

        if (_hoverPending)
        {
            _hoverPending = false;
            UpdateHover();
        }

        if (_selectionPending)
        {
            _selectionPending = false;
            UpdateSelectionGeometry();
        }

        // TransformToVisual 已包含 Composition 视差，动画结束后多跟踪几帧以捕获 DWM 的最终落点。
        if (EditorPresenter.HasActiveLayerParallaxAnimation)
        {
            ExtendLayerParallaxSettleGrace();
        }

        if (Stopwatch.GetTimestamp() < _layerParallaxSettleDeadline)
        {
            ScheduleParallaxOutlines();
        }
        else
        {
            SetOutlineRendering(_selectionPending || _hoverPending);
        }
    }
    private async void OnSceneSaved(object? sender, SceneChangedEventArgs args)
    {
        await OnViewAsync(() =>
        {
            if (ViewModel.Scene?.SceneId == args.SceneId)
            {
                ViewModel.RefreshSaveStatus();
            }

            if (!_scenes.HasPendingChanges(args.SceneId))
            {
                _saveToasts.Close(args.SceneId);
            }
        });
    }

    private async void OnSaveFailed(object? sender, SceneChangedEventArgs args)
    {
        await OnViewAsync(() =>
        {
            if (ViewModel.Scene?.SceneId == args.SceneId)
            {
                ViewModel.RefreshSaveStatus();
            }

            _saveToasts.Replace(args.SceneId, ShowMessage("场景尚未保存", args.Error?.Message ?? "请检查数据目录是否可写。"));
        });
    }

    private async Task OnViewAsync(Action action)
    {
        var window = _window;
        if (!_loaded || window == null)
        {
            return;
        }

        try
        {
            if (window.CoreWindow.Dispatcher.HasThreadAccess)
            {
                action();
            }
            else
            {
                await window.CoreWindow.Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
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
            System.Diagnostics.Debug.WriteLine($"无法刷新场景编辑器：{exception}");
        }
    }

    private void OnNavigationChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!_loaded || !ReferenceEquals(sender, EditorNavigation))
        {
            return;
        }

        var item = args.AddedItems.OfType<PivotItem>().LastOrDefault();
        if (item == null)
        {
            return;
        }

        var index = EditorNavigation.Items.IndexOf(item);
        if (index >= 0)
        {
            ShowTab((SceneEditorTab)index);
        }
    }

    private void ShowTab(SceneEditorTab tab)
    {
        EndDrag();
        ClearTreePointer();
        SetHoveredTreeItem(null);
        ClearHover();
        ViewModel.ActiveTab = tab;
        ResetCanvasInteractionState();
        ApplyCanvasViewport();
        RefreshFeatureEditorTargets();
        InvalidateSelectionGeometry();
    }

    private void OnContentSizeChanged(object sender, SizeChangedEventArgs args)
    {
        _mainContentSize = args.NewSize;
        ApplyCanvasViewport();
        ViewModel.SidePanelWidth = Math.Clamp((args.NewSize.Width - 320) / 2, 200, 341);
        HomePanel.MaxHeight = Math.Max(240, args.NewSize.Height - 32);
        UpdatePanelViewport();
    }

    private void OnMetadataViewModelPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(SceneEditorViewModel.PreviewImageUri) or nameof(SceneEditorViewModel.Scene))
        {
            SyncMetadataPreviewImage();
        }
    }

    private void SyncMetadataPreviewImage()
    {
        var uri = ViewModel.PreviewImageUri;
        if (Equals(_loadedMetadataPreviewUri, uri))
        {
            return;
        }

        _loadedMetadataPreviewUri = uri;
        if (uri == null)
        {
            MetadataPreviewLayer.Background = null;
            return;
        }

        var bitmap = new BitmapImage(uri)
        {
            DecodePixelWidth = 570
        };
        MetadataPreviewLayer.Background = new ImageBrush
        {
            ImageSource = bitmap,
            Stretch = Stretch.UniformToFill
        };
    }

    private async void OnCapturePreviewClick(object sender, RoutedEventArgs args)
    {
        if (!_loaded || ViewModel.IsCapturingPreview || ViewModel.Scene is not { } scene)
        {
            return;
        }

        CancelPreviewCapture();
        var cts = new CancellationTokenSource();
        _captureCts = cts;
        var targetSceneId = scene.SceneId;
        ViewModel.IsCapturingPreview = true;
        var gateAcquired = false;
        try
        {
            await _captureGate.WaitAsync(cts.Token);
            gateAcquired = true;
            var blobId = await SceneScreenshotCapture.Capture16By9Async(
                scene,
                EditorPresenter,
                CaptureHost,
                _blobs,
                cts.Token);
            if (_loaded && !cts.IsCancellationRequested && ViewModel.Scene?.SceneId == targetSceneId)
            {
                PreviewImagePicker.InvalidateSelection();
                _mediaImportRevision++;
                ViewModel.Scene.PreviewImageBlobId = blobId;
                ViewModel.RefreshPreviewImageUri();
                this.ShowSuccessToast("已截取 16:9 预览图");
            }
        }
        catch (OperationCanceledException)
        {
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
            if (gateAcquired)
            {
                _captureGate.Release();
            }

            if (ReferenceEquals(_captureCts, cts))
            {
                _captureCts = null;
            }

            cts.Dispose();
            ViewModel.IsCapturingPreview = false;
        }
    }

    private SceneCanvasResolutionInfo GetCurrentLogicalResolution()
    {
        var mode = ViewModel.ResolutionMode switch
        {
            EditorCanvasResolutionMode.Fit => "fit",
            EditorCanvasResolutionMode.Preset => "preset",
            _ => "screen"
        };

        if (ViewModel.LogicalCanvasSize is { Width: > 0, Height: > 0 } logical)
        {
            return new SceneCanvasResolutionInfo(
                ClampScreenshotDimension(logical.Width),
                ClampScreenshotDimension(logical.Height),
                mode);
        }

        if (EditorPresenter.ActualWidth > 0 && EditorPresenter.ActualHeight > 0)
        {
            return new SceneCanvasResolutionInfo(
                ClampScreenshotDimension(EditorPresenter.ActualWidth),
                ClampScreenshotDimension(EditorPresenter.ActualHeight),
                mode);
        }

        if (SceneViewport.ActualWidth > 0 && SceneViewport.ActualHeight > 0)
        {
            return new SceneCanvasResolutionInfo(
                ClampScreenshotDimension(SceneViewport.ActualWidth),
                ClampScreenshotDimension(SceneViewport.ActualHeight),
                mode);
        }

        if (MainContent.ActualWidth > 0 && MainContent.ActualHeight > 0)
        {
            return new SceneCanvasResolutionInfo(
                ClampScreenshotDimension(MainContent.ActualWidth),
                ClampScreenshotDimension(MainContent.ActualHeight),
                mode);
        }

        var fallback = IAppHost.TryGetService<IPrimaryDisplayService>()?.GetPrimaryLogicalResolution()
            ?? (EditorCanvasViewport.DefaultPrimaryWidth, EditorCanvasViewport.DefaultPrimaryHeight);
        return new SceneCanvasResolutionInfo(
            ClampScreenshotDimension(fallback.Width > 0 ? fallback.Width : EditorCanvasViewport.DefaultPrimaryWidth),
            ClampScreenshotDimension(fallback.Height > 0 ? fallback.Height : EditorCanvasViewport.DefaultPrimaryHeight),
            mode);
    }

    private static int ClampScreenshotDimension(double value)
    {
        var rounded = (int)Math.Round(value, MidpointRounding.AwayFromZero);
        return Math.Clamp(rounded, SceneEditorSessionService.MinScreenshotDimension, SceneEditorSessionService.MaxScreenshotDimension);
    }

    private async Task<SceneScreenshotData> CaptureScreenshotForMcpAsync(
        Guid? sceneId,
        int? logicalWidth,
        int? logicalHeight,
        CancellationToken cancellationToken)
    {
        if (!_loaded || _window == null)
        {
            throw new InvalidOperationException("场景编辑器尚未就绪，无法截图。");
        }

        var targetScene = sceneId is { } requestedId && requestedId != Guid.Empty && requestedId != ViewModel.Scene?.SceneId
            ? _scenes.Load(requestedId)
            : ViewModel.Scene ?? throw new InvalidOperationException("当前场景编辑器没有打开任何场景。");

        int resolvedWidth;
        int resolvedHeight;
        if (logicalWidth.HasValue && logicalHeight.HasValue)
        {
            SceneEditorSessionService.ValidateLogicalDimensions(logicalWidth.Value, logicalHeight.Value);
            resolvedWidth = logicalWidth.Value;
            resolvedHeight = logicalHeight.Value;
        }
        else
        {
            var current = GetCurrentLogicalResolution();
            resolvedWidth = current.Width;
            resolvedHeight = current.Height;
        }

        var (outputWidth, outputHeight) = SceneEditorSessionService.ComputeScreenshotOutputDimensions(resolvedWidth, resolvedHeight);

        await _captureGate.WaitAsync(cancellationToken);
        try
        {
            if (!_loaded || _window == null)
            {
                throw new InvalidOperationException("场景编辑器已关闭，无法完成截图。");
            }

            var captured = await SceneScreenshotCapture.CapturePngBytesAsync(
                targetScene,
                EditorPresenter,
                CaptureHost,
                resolvedWidth,
                resolvedHeight,
                outputWidth,
                outputHeight,
                cancellationToken);

            return new SceneScreenshotData(
                targetScene.SceneId,
                captured.PngBytes,
                resolvedWidth,
                resolvedHeight,
                captured.PixelWidth,
                captured.PixelHeight);
        }
        finally
        {
            _captureGate.Release();
        }
    }

    private sealed class EditorSessionHandle(SceneEditorPage page) : ISceneEditorSessionHandle
    {
        public SceneEditorViewModel ViewModel => page.ViewModel;

        public CoreDispatcher Dispatcher => page._window?.Dispatcher
            ?? throw new InvalidOperationException("场景编辑器窗口已关闭。");

        public SceneCanvasResolutionInfo GetCurrentLogicalResolution() => page.GetCurrentLogicalResolution();

        public Task<SceneScreenshotData> CaptureScreenshotAsync(
            Guid? sceneId,
            int? logicalWidth,
            int? logicalHeight,
            CancellationToken cancellationToken) =>
            page.CaptureScreenshotForMcpAsync(sceneId, logicalWidth, logicalHeight, cancellationToken);
    }

    private void CancelPreviewCapture()
    {
        if (_captureCts is { } cts)
        {
            _captureCts = null;
            cts.Cancel();
        }
    }

    private void OnClearPreviewClick(object sender, RoutedEventArgs args)
    {
        if (_loaded && ViewModel.Scene is { } scene)
        {
            PreviewImagePicker.InvalidateSelection();
            _mediaImportRevision++;
            scene.PreviewImageBlobId = null;
            ViewModel.RefreshPreviewImageUri();
        }
    }

    private void OnMetadataNameLostFocus(object sender, RoutedEventArgs args) => ViewModel.CommitMetadataName();

    private void OnLicensePresetFlyoutOpening(object sender, object args)
    {
        if (sender is not MenuFlyout menu)
        {
            return;
        }

        menu.Items.Clear();
        var template = (DataTemplate)Resources["LicensePresetMenuItemTemplate"];
        foreach (var preset in ViewModel.LicensePresets)
        {
            var item = (MenuFlyoutItem)template.LoadContent();
            item.DataContext = preset;
            menu.Items.Add(item);
        }
    }

    private void OnSelectLicensePresetClick(object sender, RoutedEventArgs args)
    {
        if (sender is MenuFlyoutItem { DataContext: string license } && ViewModel.Scene is { } scene)
        {
            scene.License = license;
        }
    }

    private bool IsAttitudeParallaxAvailable =>
        IAppHost.TryGetService<IAccelerometerService>()?.IsSupported == true;

    private Visibility AttitudeParallaxUnsupportedHintVisibility =>
        IsAttitudeParallaxAvailable ? Visibility.Collapsed : Visibility.Visible;

    private string FormatPointerParallaxStrength(double strength) => $"鼠标视差强度 {strength:0}%";

    private string FormatAttitudeParallaxStrength(double strength) => $"姿态视差强度 {strength:0}%";

    private bool IsImageBackground(BackgroundMode mode) => mode == BackgroundMode.Image;

    private bool CanPickVideo(BackgroundMode mode) => !IsImageBackground(mode);

    private bool CanPickWallpaper(BackgroundMode mode) => IsImageBackground(mode);

    private Visibility GetVideoControlsVisibility(BackgroundMode mode) =>
        IsImageBackground(mode) ? Visibility.Collapsed : Visibility.Visible;

    private Visibility GetWallpaperControlsVisibility(BackgroundMode mode) =>
        IsImageBackground(mode) ? Visibility.Visible : Visibility.Collapsed;

    private bool HasCustomWallpaper(string? blobId) => !string.IsNullOrWhiteSpace(blobId);

    private string GetWallpaperSourceLabel(string? blobId) =>
        HasCustomWallpaper(blobId) ? "当前使用本地图片" : "当前跟随系统锁屏壁纸";

    private Visibility GetSystemWallpaperButtonVisibility(string? blobId) =>
        HasCustomWallpaper(blobId) ? Visibility.Visible : Visibility.Collapsed;

    private void OnUseSystemWallpaperClick(object sender, RoutedEventArgs args)
    {
        if (_loaded && ViewModel.Scene?.Background is { Mode: BackgroundMode.Image } background)
        {
            WallpaperPicker.InvalidateSelection();
            _mediaImportRevision++;
            background.ImageBlobId = null;
        }
    }

    private void OnTreeKeyDown(object sender, KeyRoutedEventArgs args)
    {
        // The inner ListView handles navigation first. Follow its focus for single selection.
        if (!_loaded || _window?.CoreWindow is not { } window
            || args.Key is not (VirtualKey.Up or VirtualKey.Down or VirtualKey.Home or VirtualKey.End
                or VirtualKey.PageUp or VirtualKey.PageDown)
            || ((window.GetKeyState(VirtualKey.Control) | window.GetKeyState(VirtualKey.Menu)) & CoreVirtualKeyStates.Down) != 0)
        {
            return;
        }

        if (FocusManager.GetFocusedElement() is TreeViewItem row && ResolveTreeItem(row) is { } item)
        {
            ViewModel.Select(item.Model);
        }
    }

    private void OnTreeItemInvoked(TreeView sender, TreeViewItemInvokedEventArgs args)
    {
        if (_loaded && args.InvokedItem is SceneTreeItem item)
        {
            QueueEditorAction(() => ViewModel.Select(item.Model));
        }
    }

    private void OnTreeDragOver(object sender, DragEventArgs args)
    {
        if (HandleFileDragOver(args))
        {
            return;
        }

        var location = TryGetDraggedModel(out var model) && _loaded
            ? ResolveTreeDropLocation(args.GetPosition(SceneTree), model)
            : null;
        args.AcceptedOperation = DataPackageOperation.None;
        args.Handled = true;
        TreeDropIndicator.Visibility = Visibility.Collapsed;
        if (location is { } target)
        {
            args.AcceptedOperation = DataPackageOperation.Copy;
            ShowTreeDropIndicator(target);
            args.DragUIOverride.Caption = GetTreeDropCaption(target);
        }
    }

    private void OnTreeDragLeave(object sender, DragEventArgs args) =>
        TreeDropIndicator.Visibility = Visibility.Collapsed;

    private void OnTreeDrop(object sender, DragEventArgs args)
    {
        if (IsFileDrag(args))
        {
            OnMediaFileDrop(SceneTree, args);
            return;
        }

        var target = ResolveTreeDropTarget(args);
        args.Handled = true;
        if (target is not { } destination)
        {
            args.AcceptedOperation = DataPackageOperation.None;
            return;
        }

        args.AcceptedOperation = DataPackageOperation.Copy;
        CommitTreeDrop(destination);
    }

    private void OnPageDrop(object sender, DragEventArgs args)
    {
        if (args.Handled || ViewModel.ActiveTab != SceneEditorTab.Components
            || (!TryGetDraggedModel(out _) && !IsFileDrag(args)))
        {
            return;
        }

        var bounds = new Rect(0, 0, SceneTree.ActualWidth, SceneTree.ActualHeight);
        if (bounds.Contains(args.GetPosition(SceneTree)))
        {
            OnTreeDrop(SceneTree, args);
        }
    }

    private void CommitTreeDrop((SceneTreeItem Parent, int Index) target)
    {
        var libraryItem = _draggedLibraryItem;
        var treeItem = _draggedTreeItem;
        ClearDragPayload();
        if (libraryItem == null && treeItem == null)
        {
            return;
        }

        QueueEditorAction(() =>
        {
            if (libraryItem != null)
            {
                ViewModel.AddComponent(libraryItem, target.Parent, target.Index);
            }
            else if (treeItem != null)
            {
                ViewModel.MoveItem(treeItem, target.Parent, target.Index);
            }
        });
    }

    private (SceneTreeItem Parent, int Index)? ResolveTreeDropTarget(DragEventArgs args)
    {
        if (!_loaded || !TryGetDraggedModel(out var model))
        {
            return null;
        }

        return ResolveTreeDropTarget(args.GetPosition(SceneTree), model);
    }

    private (SceneTreeItem Parent, int Index)? ResolveTreeDropTarget(Point point, object model) =>
        ResolveTreeDropLocation(point, model)?.Destination;

    private TreeDropLocation? ResolveTreeDropLocation(Point point, object model)
    {
        if (!new Rect(0, 0, SceneTree.ActualWidth, SceneTree.ActualHeight).Contains(point))
        {
            return null;
        }

        foreach (var row in FindVisuals(SceneTree).OfType<TreeViewItem>())
        {
            if (row.ActualWidth <= 0 || row.ActualHeight <= 0
                || SceneTree.ItemFromContainer(row) is not SceneTreeItem target)
            {
                continue;
            }

            var bounds = row.TransformToVisual(SceneTree)
                .TransformBounds(new Rect(0, 0, row.ActualWidth, row.ActualHeight));
            if (bounds.Contains(point))
            {
                var ratio = (point.Y - bounds.Y) / bounds.Height;
                var region = target.Model is SceneSettings ? TreeDropRegion.Inside : GetTreeDropRegion(target, ratio);
                return ResolveTreeDropTarget(target, model, region) is { } destination
                    ? new TreeDropLocation(destination, target, region, bounds)
                    : null;
            }
        }

        return null;
    }

    private readonly record struct TreeDropLocation(
        (SceneTreeItem Parent, int Index) Destination,
        SceneTreeItem Target,
        TreeDropRegion Region,
        Rect Bounds);

    private static IEnumerable<FrameworkElement> FindVisuals(DependencyObject parent)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is FrameworkElement element)
            {
                yield return element;
            }

            foreach (var descendant in FindVisuals(child))
            {
                yield return descendant;
            }
        }
    }

    private void OnAddComponentDoubleTapped(object sender, DoubleTappedRoutedEventArgs args)
    {
        var info = FindData<ComponentRegisterInfo>(args.OriginalSource as DependencyObject);
        if (!_loaded || info == null || !ViewModel.AddComponentCommand.CanExecute(info))
        {
            return;
        }

        TryAction(() => ViewModel.AddComponentCommand.Execute(info));
        args.Handled = true;
    }

    private void OnLibraryDragItemsStarting(object sender, DragItemsStartingEventArgs args)
    {
        var info = args.Items.OfType<ComponentRegisterInfo>().FirstOrDefault();
        if (info == null)
        {
            args.Cancel = true;
            return;
        }

        _draggedLibraryItem = info;
        _draggedTreeItem = null;
        args.Data.SetText(SceneDragDataFormat);
        args.Data.RequestedOperation = DataPackageOperation.Copy;
    }

    private void OnTreePointerPressed(object sender, PointerRoutedEventArgs args)
    {
        var point = args.GetCurrentPoint(SceneTree);
        if (!_loaded
            || args.Pointer.PointerDeviceType == PointerDeviceType.Touch
            || !point.Properties.IsLeftButtonPressed
            || FindParent<ButtonBase>(args.OriginalSource as DependencyObject) != null
            || FindParent<TreeViewItem>(args.OriginalSource as DependencyObject) is not { } row
            || SceneTree.ItemFromContainer(row) is not SceneTreeItem { Model: ComponentSettings or LayerSettings } item)
        {
            return;
        }

        _pressedTreeItem = item;
        _treePointer = args.Pointer;
        _treePressPoint = point.Position;
    }

    private void OnTreePointerMoved(object sender, PointerRoutedEventArgs args)
    {
        if (_treePointer?.PointerId != args.Pointer.PointerId || _pressedTreeItem is not { } item)
        {
            return;
        }

        var point = args.GetCurrentPoint(SceneTree);
        if (!point.Properties.IsLeftButtonPressed)
        {
            ClearTreePointer();
            return;
        }

        const double dragThreshold = 4;
        if (_draggedTreeItem == null)
        {
            if (Math.Abs(point.Position.X - _treePressPoint.X) < dragThreshold
                && Math.Abs(point.Position.Y - _treePressPoint.Y) < dragThreshold)
            {
                return;
            }

            _draggedTreeItem = item;
            SetHoveredTreeItem(null);
            ViewModel.Select(item.Model);
            CapturePointer(args.Pointer);
        }

        var target = ResolveTreeDropLocation(point.Position, item.Model);
        TreeDropIndicator.Visibility = Visibility.Collapsed;
        var caption = "无法放置";
        if (target is { } location)
        {
            ShowTreeDropIndicator(location);
            caption = GetTreeDropCaption(location);
        }
        else if (!new Rect(0, 0, SceneTree.ActualWidth, SceneTree.ActualHeight).Contains(point.Position)
            && ResolveCanvasDrop(args.GetCurrentPoint(SceneViewport).Position, item.Model) is { } canvasTarget)
        {
            caption = $"放入 {canvasTarget.Parent.Title}";
        }

        var pointer = args.GetCurrentPoint(PageRoot).Position;
        const double offset = 14;
        TreeDragHint.Content = caption;
        TreeDragHint.Measure(new Size(PageRoot.ActualWidth, PageRoot.ActualHeight));
        var size = TreeDragHint.DesiredSize;
        var left = pointer.X + offset + size.Width <= PageRoot.ActualWidth
            ? pointer.X + offset : pointer.X - offset - size.Width;
        var top = pointer.Y + offset + size.Height <= PageRoot.ActualHeight
            ? pointer.Y + offset : pointer.Y - offset - size.Height;
        TreeDragHintPopup.HorizontalOffset = Math.Max(0, left);
        TreeDragHintPopup.VerticalOffset = Math.Max(0, top);
        TreeDragHintPopup.IsOpen = true;
    }

    private static string GetTreeDropCaption(TreeDropLocation location) => location.Region switch
    {
        TreeDropRegion.Before => $"移到 {location.Target.Title} 前面",
        TreeDropRegion.After => $"移到 {location.Target.Title} 后面",
        _ => $"放入 {location.Destination.Parent.Title}"
    };

    private void ShowTreeDropIndicator(TreeDropLocation location)
    {
        var transform = SceneTree.TransformToVisual(PageRoot);
        var row = transform.TransformBounds(location.Bounds);
        var viewport = transform.TransformBounds(new Rect(0, 0, SceneTree.ActualWidth, SceneTree.ActualHeight));
        var top = Math.Max(row.Top, viewport.Top);
        var bottom = Math.Min(row.Bottom, viewport.Bottom);
        var inside = location.Region == TreeDropRegion.Inside;
        TreeDropIndicator.BorderThickness = inside ? new Thickness(2) : new Thickness(0, 2, 0, 0);
        TreeDropIndicator.Width = row.Width;
        TreeDropIndicator.Height = inside ? bottom - top : 2;
        Canvas.SetLeft(TreeDropIndicator, row.X);
        Canvas.SetTop(TreeDropIndicator, location.Region == TreeDropRegion.After ? bottom - 2 : top);
        TreeDropIndicator.Visibility = Visibility.Visible;
    }

    private void OnTreePointerReleased(object sender, PointerRoutedEventArgs args)
    {
        if (_treePointer?.PointerId != args.Pointer.PointerId)
        {
            return;
        }

        try
        {
            if (_draggedTreeItem is not { } item)
            {
                return;
            }

            args.Handled = true;
            var point = args.GetCurrentPoint(SceneTree).Position;
            if (new Rect(0, 0, SceneTree.ActualWidth, SceneTree.ActualHeight).Contains(point))
            {
                if (ResolveTreeDropTarget(point, item.Model) is { } target)
                {
                    CommitTreeDrop(target);
                }
            }
            else
            {
                DropOnCanvas(args.GetCurrentPoint(SceneViewport).Position, item.Model);
            }
        }
        finally
        {
            ClearTreePointer();
        }
    }

    private void OnTreePointerCanceled(object sender, PointerRoutedEventArgs args)
    {
        if (_treePointer?.PointerId == args.Pointer.PointerId)
        {
            ClearTreePointer();
        }
    }

    private void OnEditorPointerExited(object sender, PointerRoutedEventArgs args)
    {
        var point = args.GetCurrentPoint(this).Position;
        if (!new Rect(0, 0, ActualWidth, ActualHeight).Contains(point))
        {
            OnTreePointerCanceled(sender, args);
        }
    }

    private void OnTreePointerCaptureLost(object sender, PointerRoutedEventArgs args)
    {
        if (ReferenceEquals(args.OriginalSource, this))
        {
            OnTreePointerCanceled(sender, args);
        }
    }

    private void ClearTreePointer()
    {
        var pointer = _treePointer;
        _treePointer = null;
        _pressedTreeItem = null;
        _draggedTreeItem = null;
        SetHoveredTreeItem(null);
        TreeDropIndicator.Visibility = Visibility.Collapsed;
        TreeDragHintPopup.IsOpen = false;
        if (pointer != null)
        {
            ReleasePointerCapture(pointer);
        }
    }

    private void SetHoveredTreeItem(SceneTreeItem? item)
    {
        if (ReferenceEquals(_hoveredTreeItem, item))
        {
            return;
        }

        if (_hoveredTreeItem != null)
        {
            _hoveredTreeItem.IsPointerOver = false;
        }

        _hoveredTreeItem = item;
        if (_hoveredTreeItem != null)
        {
            _hoveredTreeItem.IsPointerOver = true;
        }
    }

    private SceneTreeItem? ResolveTreeItem(object sender)
    {
        if (sender is not TreeViewItem row)
        {
            return null;
        }

        try
        {
            if (SceneTree.ItemFromContainer(row) is SceneTreeItem item)
            {
                return item;
            }
        }
        catch
        {
        }

        return row.DataContext as SceneTreeItem;
    }

    private void OnTreeItemPointerEntered(object sender, PointerRoutedEventArgs args)
    {
        if (!_loaded || _draggedTreeItem != null)
        {
            return;
        }

        if (ResolveTreeItem(sender) is { } item)
        {
            SetHoveredTreeItem(item);
        }
    }

    private void OnTreeItemPointerExited(object sender, PointerRoutedEventArgs args)
    {
        if (ResolveTreeItem(sender) is { } item && ReferenceEquals(_hoveredTreeItem, item))
        {
            SetHoveredTreeItem(null);
        }
    }

    private void OnTreeItemUnloaded(object sender, RoutedEventArgs args)
    {
        if (sender is TreeViewItem row && ReferenceEquals(_hoveredTreeItem, row.DataContext))
        {
            SetHoveredTreeItem(null);
        }
    }

    private void OnSceneTreePointerExited(object sender, PointerRoutedEventArgs args) => SetHoveredTreeItem(null);

    private void OnTreeActionDoubleTapped(object sender, DoubleTappedRoutedEventArgs args) => args.Handled = true;

    private void OnDragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args) => ClearDragPayload();

    private void ClearDragPayload()
    {
        _draggedTreeItem = null;
        TreeDropIndicator.Visibility = Visibility.Collapsed;
        _draggedLibraryItem = null;
    }

    private void OnAddLayerClick(object sender, RoutedEventArgs args) => TryAction(ViewModel.AddLayer);
    private void RefreshInspector()
    {
        if (_updatingInspector)
        {
            _inspectorAgain = true;
            return;
        }

        _updatingInspector = true;
        try
        {
            do
            {
                _inspectorAgain = false;
                var model = ViewModel.SelectedModel;
                var previous = ViewModel.InspectorSections.ToArray();
                List<InspectorSection> desired = [];
                if (model is ComponentSettings component)
                {
                    var info = ViewModel.Library.FirstOrDefault(entry => entry.Id == component.Id);
                    var title = info == null || component.HasMissingSettings ? $"缺少插件 · {component.Id}" : info.Name;
                    var existing = previous.FirstOrDefault(section => section.Feature == null && ReferenceEquals(section.Model, component) && ReferenceEquals(section.Settings, component.Settings) && section.Title == title);
                    if (existing != null)
                    {
                        desired.Add(existing);
                    }
                    else
                    {
                        var editor = _components.CreateSettingsControl(component);
                        desired.Add(new InspectorSection(title, editor, component, component.Settings));
                    }
                }
                else if (model is LayerSettings layer)
                {
                    desired.Add(previous.FirstOrDefault(section => section.Feature == null && ReferenceEquals(section.Model, layer)) ?? new InspectorSection("图层布局", null, layer, layer));
                }

                if (model is IFeatureContainer container)
                {
                    foreach (var feature in container.Features.ToArray())
                    {
                        var metadata = _featureRegistry.Find(feature.Id);
                        var title = metadata == null || feature.HasMissingSettings ? $"缺少插件 · {feature.Id}" : metadata.Name;
                        var existing = previous.FirstOrDefault(section => ReferenceEquals(section.Model, model) && ReferenceEquals(section.Feature, feature) && ReferenceEquals(section.Settings, feature.Settings) && section.Title == title);
                        if (existing != null)
                        {
                            desired.Add(existing);
                        }
                        else
                        {
                            var editor = _features.CreateSettingsControl(feature);
                            desired.Add(new InspectorSection(title, editor, model, feature.Settings, container, feature));
                        }
                    }
                }

                if (!ReferenceEquals(model, ViewModel.SelectedModel))
                {
                    _inspectorAgain = true;
                    continue;
                }

                foreach (var removed in ViewModel.InspectorSections.Where(section => !desired.Contains(section)).ToArray())
                {
                    if (removed.Editor is FeatureSettingsControlBase featureEditor)
                    {
                        featureEditor.TargetElement = null;
                    }
                    if (removed.Editor is ISceneBlobContextTarget blobTarget)
                    {
                        blobTarget.BlobUriConverter = null;
                    }
                    removed.Dispose();
                    ViewModel.InspectorSections.Remove(removed);
                }

                for (var index = 0; index < desired.Count; index++)
                {
                    var current = ViewModel.InspectorSections.IndexOf(desired[index]);
                    if (current < 0)
                    {
                        ViewModel.InspectorSections.Insert(index, desired[index]);
                    }
                    else if (current != index)
                    {
                        ViewModel.InspectorSections.Move(current, index);
                    }
                }
            }
            while (_inspectorAgain);
        }
        catch (Exception exception)
        {
            foreach (var section in ViewModel.InspectorSections)
            {
                if (section.Editor is FeatureSettingsControlBase featureEditor)
                {
                    featureEditor.TargetElement = null;
                }
                if (section.Editor is ISceneBlobContextTarget blobTarget)
                {
                    blobTarget.BlobUriConverter = null;
                }
                section.Dispose();
            }
            ViewModel.InspectorSections.Clear();
            ShowError(exception);
        }
        finally
        {
            _updatingInspector = false;
            RefreshFeatureEditorTargets();
        }
    }

    private void RefreshFeatureEditorTargets()
    {
        FrameworkElement? presenter = null;
        if (_loaded && ViewModel.ShowComponents && ViewModel.InspectorSections.Any(section =>
            section.Editor is FeatureSettingsControlBase && ReferenceEquals(section.Model, ViewModel.SelectedModel)))
        {
            presenter = ReferenceEquals(ViewModel.SelectedModel, ViewModel.Scene)
                ? EditorPresenter
                : FindModelPresenter(ViewModel.SelectedModel!);
        }

        var decoratorHost = presenter as IDecoratorHost;
        if (!ReferenceEquals(_featureDecoratorHost, decoratorHost))
        {
            if (_featureDecoratorHost != null)
            {
                _featureDecoratorHost.Decorators.Changed -= OnFeatureDecoratorsChanged;
            }
            _featureDecoratorHost = decoratorHost;
            if (_featureDecoratorHost != null)
            {
                _featureDecoratorHost.Decorators.Changed += OnFeatureDecoratorsChanged;
            }
        }

        var selectedVisible = ViewModel.SelectedItem is not { IsEffectivelyHidden: true };
        var featureTarget = BackgroundFeature.ResolveBackgroundTarget(presenter);
        foreach (var section in ViewModel.InspectorSections)
        {
            if (section.Editor is FeatureSettingsControlBase editor)
            {
                var target = ReferenceEquals(section.Model, ViewModel.SelectedModel) && section.IsFeatureEnabled
                    ? editor is LayoutSettingsControl ? presenter : (selectedVisible ? featureTarget : null)
                    : null;

                if (!ReferenceEquals(editor.TargetElement, target))
                {
                    editor.TargetElement = target;
                }

                var blobContext = presenter != null && ReferenceEquals(section.Model, ViewModel.SelectedModel)
                    ? EditorPresenter.BlobUriConverter
                    : null;
                if (!ReferenceEquals(editor.BlobUriConverter, blobContext))
                {
                    editor.BlobUriConverter = blobContext;
                }
            }
            else if (section.Editor is ISceneBlobContextTarget blobTarget)
            {
                var blobContext = _loaded && ReferenceEquals(section.Model, ViewModel.SelectedModel)
                    ? EditorPresenter.BlobUriConverter
                    : null;
                if (!ReferenceEquals(blobTarget.BlobUriConverter, blobContext))
                {
                    blobTarget.BlobUriConverter = blobContext;
                }
            }
        }

        TransformSettingsControl? activeTransformControl = null;
        if (_loaded && ViewModel.ShowComponents
            && ViewModel.SelectedItem is { Model: ComponentSettings, IsEffectivelyVisible: true, IsEffectivelyLocked: false })
        {
            foreach (var section in ViewModel.InspectorSections)
            {
                if (section.Editor is not TransformSettingsControl control || !section.IsFeatureEnabled
                    || !ReferenceEquals(section.Model, ViewModel.SelectedModel))
                {
                    continue;
                }

                if (ReferenceEquals(control, _lastTransformControl))
                {
                    activeTransformControl = control;
                    break;
                }

                if (activeTransformControl == null || control.Values?.Is3D == false)
                {
                    activeTransformControl = control;
                }
            }

            if (!ReferenceEquals(_lastTransformControl, activeTransformControl))
            {
                _lastTransformControl = null;
            }
        }

        if (!ReferenceEquals(_observedTransformControl, activeTransformControl))
        {
            if (_observedTransformControl != null)
            {
                _observedTransformControl.HandleFocusChanged -= OnTransformFocusChanged;
            }

            _observedTransformControl = activeTransformControl;
            if (_observedTransformControl != null)
            {
                _observedTransformControl.HandleFocusChanged += OnTransformFocusChanged;
            }
        }

        SyncTransformFocus();
    }

    private void ActivateTransformEditor(DependencyObject? source)
    {
        if (!_loaded || _dragPointer != null || FindParent<TransformSettingsControl>(source) is not { } editor
            || ReferenceEquals(editor, _lastTransformControl)
            || !ViewModel.InspectorSections.Any(section => ReferenceEquals(section.Editor, editor)
                && section.IsFeatureEnabled && ReferenceEquals(section.Model, ViewModel.SelectedModel)))
        {
            return;
        }

        _lastTransformControl = editor;
        RefreshFeatureEditorTargets();
        ScheduleSelectionGeometryUpdate();
    }

    private TransformSettingsBase? GetActiveTransform() =>
        ViewModel.GetTransform(_observedTransformControl?.Values?.Is3D == true);

    private void OnTransformFocusChanged(object? sender, EventArgs args)
    {
        if (_loaded && ReferenceEquals(sender, _observedTransformControl))
        {
            SyncTransformFocus();
            ScheduleSelectionGeometryUpdate();
        }
    }

    private void SyncTransformFocus()
    {
        var mode = _observedTransformControl?.HandleMode ?? TransformHandleMode.None;
        ViewModel.IsScaleFieldFocused = _observedTransformControl?.IsScaleFieldFocused == true;
        ViewModel.IsAxisFieldFocused = mode != TransformHandleMode.None;
        if (_dragMode == CanvasDragMode.Scale && !ViewModel.IsScaleFieldFocused
            || _axisDrag != null && _axisDrag.Mode != mode)
        {
            EndDrag();
        }
    }

    private void OnFeatureDecoratorsChanged(object? sender, EventArgs args) => RefreshFeatureEditorTargets();

    private void OnAddFeatureMenuOpening(object sender, object args)
    {
        if (sender is not MenuFlyout menu)
        {
            return;
        }

        _featureTarget = ViewModel.SelectedModel as IFeatureContainer;
        menu.Items.Clear();
        if (_featureTarget == null)
        {
            menu.Items.Add((MenuFlyoutItem)Resources["NoAvailableFeaturesMenuItem"]);
            return;
        }

        var target = ViewModel.SelectedModel switch
        {
            ComponentSettings => typeof(ComponentPresenter),
            LayerSettings => typeof(LayerPresenter),
            _ => typeof(ScenePresenter)
        };
        var template = (DataTemplate)Resources["AddFeatureMenuItemTemplate"];
        foreach (var info in _featureRegistry.Registered.Where(info =>
            info.CanAttach(target, _featureTarget) && _featureTarget.Features.All(feature => feature.Id != info.Id)))
        {
            var item = (MenuFlyoutItem)template.LoadContent();
            item.DataContext = info;
            menu.Items.Add(item);
        }

        if (menu.Items.Count == 0)
        {
            menu.Items.Add((MenuFlyoutItem)Resources["NoAvailableFeaturesMenuItem"]);
        }
    }

    private void OnAddFeatureClick(object sender, RoutedEventArgs args)
    {
        if (sender is not FrameworkElement { DataContext: FeatureRegisterInfo info } || _featureTarget == null || !ReferenceEquals(_featureTarget, ViewModel.SelectedModel)
            || _featureTarget.Features.Any(feature => feature.Id == info.Id))
        {
            return;
        }

        TryAction(() =>
        {
            var feature = new FeatureInfo
            {
                Id = info.Id
            };
            if (info.ClientSettingsType != null)
            {
                feature.GetSettingsOrCreate(info.ClientSettingsType);
            }

            _featureTarget.Features.Add(feature);
        });
    }

    private void OnVideoBlobPicked(object? sender, string fileName)
    {
        if (_loaded && ViewModel.Scene is { } scene)
        {
            _mediaImportRevision++;
            scene.Background.Mode = BackgroundMode.Video;
            this.ShowSuccessToast($"已设置视频背景：{fileName}");
        }
    }

    private void OnTreeRightTapped(object sender, RightTappedRoutedEventArgs args)
    {
        var item = FindData<SceneTreeItem>(args.OriginalSource as DependencyObject);
        if (item != null)
        {
            ViewModel.Select(item.Model);
        }

        GetContextMenu("TreeContextMenu").ShowAt(SceneTree, args.GetPosition(SceneTree));
        args.Handled = true;
    }

    private async void OnRenameSelectionClick(object sender, RoutedEventArgs args)
    {
        var selected = ViewModel.SelectedItem;
        if (selected == null)
        {
            return;
        }

        try
        {
            var name = await AskNameAsync("重命名", selected.Title);
            if (name == null)
            {
                return;
            }

            switch (selected.Model)
            {
                case SceneSettings scene:
                    scene.Name = name;
                    break;
                case LayerSettings layer:
                    layer.Name = name;
                    break;
                case ComponentSettings component:
                    component.Name = name;
                    break;
            }
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private void OnMoveSelectionUpClick(object sender, RoutedEventArgs args) => TryAction(() => ViewModel.MoveSelection(-1));
    private void OnMoveSelectionDownClick(object sender, RoutedEventArgs args) => TryAction(() => ViewModel.MoveSelection(1));
    private void OnDeleteSelectionClick(object sender, RoutedEventArgs args) => TryAction(ViewModel.DeleteSelection);
    private async Task<string?> AskNameAsync(string title, string initial)
    {
        ViewModel.DialogTitle = title;
        ViewModel.DialogName = initial;
        ViewModel.DialogNameError = "";
        PrepareDialog(NameDialog);
        return await NameDialog.ShowAsync() == ContentDialogResult.Primary ? ViewModel.DialogName.Trim() : null;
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

    private MenuFlyout GetContextMenu(string resourceKey)
    {
        var menu = (MenuFlyout)Resources[resourceKey];
        foreach (var item in menu.Items)
        {
            item.DataContext = ViewModel;
        }

        return menu;
    }

    private void PrepareDialog(ContentDialog dialog)
    {
        dialog.DataContext = ViewModel;
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362))
        {
            dialog.XamlRoot = PageRoot.XamlRoot;
        }
    }

    private void OnCanvasPointerPressed(object sender, PointerRoutedEventArgs args)
    {
        if (ViewModel.ActiveTab != SceneEditorTab.Components)
        {
            return;
        }

        if (TrackTouchPointerDown(args))
        {
            return;
        }

        var point = args.GetCurrentPoint(SceneViewport);
        if (ViewModel.CanAdjustZoom
            && (point.Properties.IsMiddleButtonPressed
                || (_isSpacePanningKeyDown && IsPrimaryCanvasPointer(args, SceneViewport))))
        {
            StartPanDrag(args, point.Position);
            return;
        }

        var presenter = ResolveComponentPresenterAtPoint(
            point.Position,
            IsControlPressed(args));
        if (presenter?.Settings is not { } settings)
        {
            return;
        }

        ViewModel.Select(settings);
        ClearHover();
        if (!point.Properties.IsLeftButtonPressed)
        {
            return;
        }

        StartDrag(args, CanvasDragMode.Move);
    }

    private static bool IsPrimaryCanvasPointer(PointerRoutedEventArgs args, UIElement relativeTo) =>
        args.Pointer.PointerDeviceType != PointerDeviceType.Mouse
        || args.GetCurrentPoint(relativeTo).Properties.IsLeftButtonPressed;

    private void OnResizePointerPressed(object sender, PointerRoutedEventArgs args)
    {
        if (ViewModel.ActiveTab != SceneEditorTab.Components
            || (_isSpacePanningKeyDown && ViewModel.CanAdjustZoom)
            || sender is not FrameworkElement { Tag: string tag }
            || !IsPrimaryCanvasPointer(args, SceneViewport))
        {
            return;
        }

        if (TrackTouchPointerDown(args))
        {
            return;
        }

        args.Handled = true;
        _resizeCorner = Enum.Parse<ResizeCorner>(tag);
        if (ViewModel.IsScaleHandleMode)
        {
            StartTransformDrag(args, CanvasDragMode.Scale);
        }
        else
        {
            StartDrag(args, CanvasDragMode.Resize);
        }
    }

    private void OnAxisPointerPressed(object sender, PointerRoutedEventArgs args)
    {
        if (!ViewModel.ShowAxisHandles || _dragPointer != null || (_isSpacePanningKeyDown && ViewModel.CanAdjustZoom)
            || !IsPrimaryCanvasPointer(args, SceneViewport)
            || args.OriginalSource is not FrameworkElement { Tag: string tag }
            || !Enum.TryParse<TransformAxis>(tag, out var axis)
            || AxisHandles.Layout.Mode != _observedTransformControl?.HandleMode
            || TrackTouchPointerDown(args))
        {
            return;
        }

        args.Handled = true;
        StartTransformDrag(args, CanvasDragMode.Axis, axis);
    }

    private void OnRotateHandlePointerPressed(object sender, PointerRoutedEventArgs args)
    {
        if (ViewModel.ActiveTab != SceneEditorTab.Components
            || (_isSpacePanningKeyDown && ViewModel.CanAdjustZoom)
            || !IsPrimaryCanvasPointer(args, SceneViewport))
        {
            return;
        }

        if (TrackTouchPointerDown(args))
        {
            return;
        }

        args.Handled = true;
        StartTransformDrag(args, CanvasDragMode.Rotate);
    }

    private void OnOriginHandlePointerPressed(object sender, PointerRoutedEventArgs args)
    {
        if (ViewModel.ActiveTab != SceneEditorTab.Components
            || (_isSpacePanningKeyDown && ViewModel.CanAdjustZoom)
            || !IsPrimaryCanvasPointer(args, SceneViewport))
        {
            return;
        }

        if (TrackTouchPointerDown(args))
        {
            return;
        }

        args.Handled = true;
        StartTransformDrag(args, CanvasDragMode.Origin);
    }

    private void StartDrag(PointerRoutedEventArgs args, CanvasDragMode mode)
    {
        if (ViewModel.SelectedItem is not { Model: ComponentSettings component, IsEffectivelyLocked: false, IsEffectivelyVisible: true }
            || FindSelectedPresenter() is not ComponentPresenter target)
        {
            return;
        }

        var panel = FindParent<Panel>(VisualTreeHelper.GetParent(target));
        if (panel == null)
        {
            return;
        }

        EndDrag();
        _pendingDropAlignments.Remove(component);
        var resizing = mode == CanvasDragMode.Resize;
        _dragStart = args.GetCurrentPoint(SceneViewport).Position;
        _dragPanel = panel;
        _dragKind = panel switch
        {
            StackPanel => LayoutKind.StackPanel,
            CommunityToolkit.WinUI.Controls.WrapPanel => LayoutKind.WrapPanel,
            Canvas => LayoutKind.Canvas,
            _ => LayoutKind.Grid
        };
        var stackMove = !resizing && SceneLayoutEditing.ReordersChildrenOnCanvasDrop(panel);
        _layoutArea = GetLayoutArea(panel, target);
        // 在自动创建布局特性改变对齐或边距之前读取未变换布局边界。
        _startBounds = SceneLayoutEditing.GetLayoutBounds(target, panel, _layoutArea);
        _dragVisualStartBounds = GetElementPanelBounds(target, panel, _layoutArea, _startBounds);
        _dragViewportToPanel = TryGetTransform(SceneViewport, panel);
        _dragPanelToViewport = SceneTransformEditing.FromGeneralTransform(TryGetTransform(panel, SceneViewport));
        if (HasProjection(panel))
        {
            var depth = 0f;
            if ((!resizing && !stackMove && !SceneProjection.TryGetDragDepth(target, SceneViewport, _dragStart, out depth))
                || !SceneProjection.TryCapture(panel, SceneViewport, out var projection, out _, depth)
                || !projection.TryInverse(out var inversePanel))
            {
                EndDrag();
                return;
            }

            _panelProjection = projection;
            _viewportToProjectedPanel = inversePanel;
        }

        _dragSnapSiblings = _dragKind is LayoutKind.Grid or LayoutKind.Canvas
            ? CollectSnapSiblings(panel, target)
            : [];
        _dragLayout = stackMove ? null : ViewModel.GetLayout(create: true);
        if (resizing)
        {
            var transform = SceneTransformEditing.GetTransform(component);
            if (HasProjection(target))
            {
                if (CapturePlane(target) is not { } captured || !captured.TryInverse(out var toLocal))
                {
                    EndDrag();
                    return;
                }

                _resizeViewportToLocal = toLocal;
            }

            _resizeLinearInverse = transform != null && SceneTransformEditing.TryGetLinearInverse(transform, out var inverse)
                ? inverse
                : null;
            _canSnapResize = _dragKind is LayoutKind.Grid or LayoutKind.Canvas
                && _resizeViewportToLocal == null && IsAxisAlignedUnitScale(transform);
        }
        else
        {
            _resizeLinearInverse = null;
            _canSnapResize = false;
        }

        _dragPanelStart = _viewportToProjectedPanel?.Map(_dragStart) ?? TransformPoint(_dragViewportToPanel, _dragStart);
        _dragPointer = args.Pointer.PointerId;
        _dragMode = mode;
        _dragChanged = false;
        _dragPresenter = target;
        _dragPresenterHitTestVisible = target.IsHitTestVisible;
        target.IsHitTestVisible = false;
        if (!SceneViewport.CapturePointer(args.Pointer))
        {
            EndDrag();
            return;
        }

        args.Handled = true;
    }

    private void StartTransformDrag(PointerRoutedEventArgs args, CanvasDragMode mode, TransformAxis? axis = null)
    {
        if (ViewModel.SelectedItem is not { Model: ComponentSettings component, IsEffectivelyLocked: false, IsEffectivelyVisible: true }
            || GetActiveTransform() is not { } transform
            || FindSelectedPresenter() is not ComponentPresenter target
            || target.ActualWidth <= 0
            || target.ActualHeight <= 0)
        {
            return;
        }

        var panel = FindParent<Panel>(VisualTreeHelper.GetParent(target));
        if (panel == null)
        {
            return;
        }

        EndDrag();
        _pendingDropAlignments.Remove(component);
        var dragStart = args.GetCurrentPoint(SceneViewport).Position;
        if (mode == CanvasDragMode.Axis)
        {
            if (transform is not Transform3DFeatureSettings three || axis == null)
            {
                return;
            }

            _axisDrag = new TransformAxisDrag(three, AxisHandles.Layout, axis.Value, dragStart);
        }
        else if (HasProjection(target))
        {
            if (CapturePlane(target) is not { } plane)
            {
                return;
            }

            _projectedDrag = ProjectedTransformDrag.Begin(transform, SceneTransformEditing.GetProjection(component),
                target.ActualWidth, target.ActualHeight, plane, _resizeCorner, dragStart);
            if (_projectedDrag == null)
            {
                return;
            }
        }
        else
        {
            var targetToViewport = SceneTransformEditing.FromGeneralTransform(TryGetTransform(target, SceneViewport));
            var panelToViewport = SceneTransformEditing.FromGeneralTransform(TryGetTransform(panel, SceneViewport));
            switch (mode)
            {
                case CanvasDragMode.Origin:
                    if (!SceneTransformEditing.TryBeginOriginDrag(
                        transform, target.ActualWidth, target.ActualHeight, targetToViewport, panelToViewport, dragStart, out _originDragState))
                    {
                        return;
                    }
                    break;
                case CanvasDragMode.Rotate:
                    if (!SceneTransformEditing.TryBeginRotateDrag(
                        transform, target.ActualWidth, target.ActualHeight, targetToViewport, panelToViewport, dragStart, out _rotateDragState))
                    {
                        return;
                    }
                    break;
                case CanvasDragMode.Scale:
                    if (!SceneTransformEditing.TryBeginScaleDrag(
                        transform, target.ActualWidth, target.ActualHeight, _resizeCorner, targetToViewport, panelToViewport, dragStart, out _scaleDragState))
                    {
                        return;
                    }
                    break;
                default:
                    return;
            }
        }

        _dragMode = mode;
        _dragTransform = transform;
        _dragPanel = panel;
        _dragStart = dragStart;
        _dragPointer = args.Pointer.PointerId;
        _dragChanged = false;
        _dragPresenter = target;
        _dragPresenterHitTestVisible = target.IsHitTestVisible;
        target.IsHitTestVisible = false;
        if (!SceneViewport.CapturePointer(args.Pointer))
        {
            EndDrag();
        }
    }

    private void OnCanvasPointerMoved(object sender, PointerRoutedEventArgs args)
    {
        if (_dragPointer != args.Pointer.PointerId)
        {
            if (ViewModel.ShowComponents && _dragPointer == null)
            {
                // 高频鼠标输入只保留本帧最后一个位置，按下和右键仍同步命中。
                _hoverPointer = (args.GetCurrentPoint(SceneViewport).Position, IsControlPressed(args));
                _hoverPending = true;
                SetOutlineRendering(true);
            }
            return;
        }

        ClearHover();
        if (_dragMode == CanvasDragMode.Pan)
        {
            HandlePanPointerMoved(args);
            return;
        }

        if (_dragPanel == null)
        {
            return;
        }

        var point = args.GetCurrentPoint(SceneViewport).Position;
        switch (_dragMode)
        {
            case CanvasDragMode.Axis:
                _axisDrag?.Update(point, IsShiftPressed(args));
                break;
            case CanvasDragMode.Origin:
                if (_projectedDrag != null && _dragTransform != null)
                {
                    _projectedDrag.MoveOrigin(_dragTransform, point, IsControlPressed(args));
                }
                else if (_dragTransform != null)
                {
                    SceneTransformEditing.UpdateOriginDrag(
                        _originDragState,
                        _dragTransform,
                        point,
                        bypassSnap: IsControlPressed(args));
                }
                break;
            case CanvasDragMode.Rotate:
                if (_projectedDrag != null && _dragTransform != null)
                {
                    _projectedDrag.Rotate(_dragTransform, point, IsShiftPressed(args));
                }
                else if (_dragTransform != null)
                {
                    SceneTransformEditing.UpdateRotateDrag(
                        ref _rotateDragState,
                        _dragTransform,
                        point,
                        snapAngle: IsShiftPressed(args));
                }
                break;
            case CanvasDragMode.Scale:
                if (_projectedDrag != null && _dragTransform != null)
                {
                    _projectedDrag.Scale(_dragTransform, point, IsShiftPressed(args));
                }
                else if (_dragTransform != null)
                {
                    SceneTransformEditing.UpdateScaleDrag(
                        _scaleDragState,
                        _dragTransform,
                        point,
                        toggleLock: IsShiftPressed(args));
                }
                break;
            case CanvasDragMode.Move:
                var moveShift = IsShiftPressed(args);
                var rawMovePoint = point;
                point = ConstrainMove(args, point);
                _dragChanged |= point.X != _dragStart.X || point.Y != _dragStart.Y;
                if (_dragKind is LayoutKind.StackPanel or LayoutKind.WrapPanel)
                {
                    ViewModel.ClearAlignmentGuides();
                    ReorderStack(point);
                }
                else
                {
                    var snapX = !moveShift || Math.Abs(rawMovePoint.X - _dragStart.X) >= Math.Abs(rawMovePoint.Y - _dragStart.Y);
                    var snapY = !moveShift || Math.Abs(rawMovePoint.X - _dragStart.X) < Math.Abs(rawMovePoint.Y - _dragStart.Y);
                    ApplyDragLayout(point, resizing: false, bypassSnap: IsControlPressed(args), snapX, snapY);
                }
                break;
            case CanvasDragMode.Resize:
                ApplyDragLayout(point, resizing: true, bypassSnap: IsControlPressed(args), snapX: _canSnapResize, snapY: _canSnapResize);
                break;
        }

        UpdateSelectionGeometry();
        args.Handled = true;
    }

    private void ApplyDragLayout(Point point, bool resizing, bool bypassSnap, bool snapX, bool snapY)
    {
        if (_dragLayout == null)
        {
            return;
        }

        var panelPoint = _viewportToProjectedPanel?.Map(point) ?? TransformPoint(_dragViewportToPanel, point);
        var rawDeltaX = panelPoint.X - _dragPanelStart.X;
        var rawDeltaY = panelPoint.Y - _dragPanelStart.Y;
        if (!double.IsFinite(rawDeltaX) || !double.IsFinite(rawDeltaY))
        {
            return;
        }
        var (mappedDeltaX, mappedDeltaY) = resizing
            ? SceneTransformEditing.MapResizeDelta(_resizeLinearInverse, rawDeltaX, rawDeltaY)
            : (rawDeltaX, rawDeltaY);
        if (resizing && _resizeViewportToLocal is { } toLocal)
        {
            var start = toLocal.Map(_dragStart);
            var current = toLocal.Map(point);
            mappedDeltaX = current.X - start.X;
            mappedDeltaY = current.Y - start.Y;
            if (!double.IsFinite(mappedDeltaX) || !double.IsFinite(mappedDeltaY))
            {
                return;
            }
        }

        var deltaX = SceneLayoutEditing.Round(mappedDeltaX);
        var deltaY = SceneLayoutEditing.Round(mappedDeltaY);
        var left = _startBounds.Left;
        var top = _startBounds.Top;
        var right = _startBounds.Right;
        var bottom = _startBounds.Bottom;
        if (resizing)
        {
            if (_resizeCorner is ResizeCorner.TopLeft or ResizeCorner.BottomLeft)
            {
                left = Math.Min(right - SceneAlignmentSnapping.MinResizeSize, left + deltaX);
            }
            else
            {
                right = Math.Max(left + SceneAlignmentSnapping.MinResizeSize, right + deltaX);
            }

            if (_resizeCorner is ResizeCorner.TopLeft or ResizeCorner.TopRight)
            {
                top = Math.Min(bottom - SceneAlignmentSnapping.MinResizeSize, top + deltaY);
            }
            else
            {
                bottom = Math.Max(top + SceneAlignmentSnapping.MinResizeSize, bottom + deltaY);
            }
        }
        else
        {
            left += deltaX;
            right += deltaX;
            top += deltaY;
            bottom += deltaY;
        }

        if (_dragKind is LayoutKind.StackPanel or LayoutKind.WrapPanel)
        {
            ViewModel.ClearAlignmentGuides();
            SceneLayoutEditing.ResizeInStack(_dragLayout, right - left, bottom - top);
        }
        else
        {
            if (!bypassSnap && (snapX || snapY))
            {
                var (thresholdX, thresholdY) = _panelProjection is { } projection
                    ? SceneAlignmentSnapping.ComputePanelThresholds(projection, panelPoint)
                    : SceneAlignmentSnapping.ComputePanelThresholds(_dragPanelToViewport);
                if (!resizing)
                {
                    var candidateVisual = new Rect(
                        _dragVisualStartBounds.X + deltaX,
                        _dragVisualStartBounds.Y + deltaY,
                        _dragVisualStartBounds.Width,
                        _dragVisualStartBounds.Height);
                    var snap = SceneAlignmentSnapping.SnapMove(
                        candidateVisual,
                        _layoutArea,
                        _dragSnapSiblings,
                        thresholdX,
                        thresholdY,
                        snapX,
                        snapY);
                    var snapOffsetX = snap.SnappedBounds.X - candidateVisual.X;
                    var snapOffsetY = snap.SnappedBounds.Y - candidateVisual.Y;
                    left += snapOffsetX;
                    right += snapOffsetX;
                    top += snapOffsetY;
                    bottom += snapOffsetY;
                    UpdateAlignmentGuides(snap);
                }
                else
                {
                    var visualOffsetX = _dragVisualStartBounds.X - (_layoutArea.X + _startBounds.X);
                    var visualOffsetY = _dragVisualStartBounds.Y - (_layoutArea.Y + _startBounds.Y);
                    var candidatePanel = new Rect(
                        _layoutArea.X + left + visualOffsetX,
                        _layoutArea.Y + top + visualOffsetY,
                        right - left,
                        bottom - top);
                    var snap = SceneAlignmentSnapping.SnapResize(
                        candidatePanel,
                        _layoutArea,
                        _dragSnapSiblings,
                        _resizeCorner,
                        thresholdX,
                        thresholdY);
                    left = snap.SnappedBounds.Left - _layoutArea.X - visualOffsetX;
                    top = snap.SnappedBounds.Top - _layoutArea.Y - visualOffsetY;
                    right = snap.SnappedBounds.Right - _layoutArea.X - visualOffsetX;
                    bottom = snap.SnappedBounds.Bottom - _layoutArea.Y - visualOffsetY;
                    UpdateAlignmentGuides(snap);
                }
            }
            else
            {
                ViewModel.ClearAlignmentGuides();
            }

            SceneLayoutEditing.ApplyBounds(
                _dragLayout,
                left,
                top,
                right - left,
                bottom - top,
                _layoutArea.Width,
                _layoutArea.Height,
                resizing,
                _dragKind == LayoutKind.Canvas,
                _dragLayout.IsAutoAlignment);
        }
    }

    private void UpdateAlignmentGuides(in SceneAlignmentSnapping.SnapResult snap)
    {
        var (lines, badges) = SceneAlignmentSnapping.BuildOverlayData(snap, _dragPanelToViewport, _panelProjection);
        ViewModel.SetAlignmentGuides(lines, badges);
    }

    private IReadOnlyList<Rect> CollectSnapSiblings(Panel panel, ComponentPresenter excluded)
    {
        List<Rect> siblings = [];
        foreach (var child in panel.Children.OfType<ComponentPresenter>())
        {
            if (ReferenceEquals(child, excluded)
                || child.Visibility != Visibility.Visible
                || child.ActualWidth <= 0
                || child.ActualHeight <= 0)
            {
                continue;
            }

            if (child.Settings is { } settings && ViewModel.FindItem(settings) is { IsEffectivelyHidden: true })
            {
                continue;
            }

            if (TryGetPanelBounds(child, panel) is { Width: > 0, Height: > 0 } bounds)
            {
                siblings.Add(bounds);
            }
        }

        return siblings;
    }

    private static Rect? TryGetPanelBounds(FrameworkElement element, Panel panel)
    {
        if (element.Transform3D != null)
        {
            if (!SceneProjection.TryCapture(element, panel, out var plane, out _))
            {
                return null;
            }

            var geometry = ProjectedGeometry(element, plane, null);
            return new Rect(geometry.X, geometry.Y, geometry.Width, geometry.Height);
        }

        if (element.ActualWidth > 0 && element.ActualHeight > 0 && TryGetTransform(element, panel) is { } transform)
        {
            try
            {
                var bounds = transform.TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
                if (double.IsFinite(bounds.X) && double.IsFinite(bounds.Y)
                    && double.IsFinite(bounds.Width) && double.IsFinite(bounds.Height))
                {
                    return bounds;
                }
            }
            catch
            {
            }
        }

        return null;
    }

    private static Rect GetElementPanelBounds(
        FrameworkElement element,
        Panel panel,
        Rect fallbackArea,
        Rect fallbackLocalBounds) =>
        TryGetPanelBounds(element, panel) ?? new Rect(
            fallbackArea.X + fallbackLocalBounds.X,
            fallbackArea.Y + fallbackLocalBounds.Y,
            fallbackLocalBounds.Width,
            fallbackLocalBounds.Height);

    private static bool IsAxisAlignedUnitScale(TransformSettingsBase? transform)
    {
        if (transform == null)
        {
            return true;
        }

        var linear = SceneTransformEditing.BuildLinear(transform);
        return Math.Abs(linear.M12) < 1e-4
            && Math.Abs(linear.M21) < 1e-4
            && Math.Abs(Math.Abs(linear.M11) - 1) < 1e-4
            && Math.Abs(Math.Abs(linear.M22) - 1) < 1e-4;
    }

    private void UpdateHover()
    {
        if (_hoverPointer is not { } pointer || _dragPointer != null || !ViewModel.ShowComponents)
        {
            ClearHover();
            return;
        }

        var presenter = ResolveComponentPresenterAtPoint(pointer.Position, pointer.Deep, out var plane);
        if (presenter?.Settings == null || ReferenceEquals(presenter.Settings, ViewModel.SelectedModel))
        {
            ClearHover();
            return;
        }

        var geometry = GetViewportGeometry(presenter, plane);
        if (ViewModel.HoverGeometry != geometry)
        {
            ViewModel.HoverGeometry = geometry;
            HoverOutline.Points = OutlinePoints(geometry);
        }
        ViewModel.ShowHover = true;
    }

    private void OnCanvasPointerExited(object sender, PointerRoutedEventArgs args)
    {
        _isPointerOverViewport = false;
        UpdateCanvasCursor();
        if (_dragPointer == null)
        {
            ClearHover();
        }
    }

    private void ClearHover()
    {
        _hoverPointer = null;
        _hoverPending = false;
        if (ViewModel.ShowHover)
        {
            ViewModel.ShowHover = false;
        }
    }

    private ComponentPresenter? ResolveComponentPresenterAtPoint(Point point, bool deep) =>
        ResolveComponentPresenterAtPoint(point, deep, out _);

    private ComponentPresenter? ResolveComponentPresenterAtPoint(Point point, bool deep, out ScenePlane? plane)
    {
        plane = null;
        if (ViewModel.IsFixedCanvasActive && !_artboardRect.Contains(point))
        {
            return null;
        }

        var source = FindComponentAtPoint(EditorPresenter, point, out plane);
        if (source == null || deep)
        {
            return source;
        }

        var target = ResolveComponentPresenter(source);
        if (target != source)
        {
            plane = HasProjection(target) ? CapturePlane(target) : null;
        }

        return target;
    }

    private ComponentPresenter? FindComponentAtPoint(DependencyObject parent, Point point, out ScenePlane? plane)
    {
        // 按原先深度优先枚举的逆序查找，首个命中即为最上层组件。
        for (var i = VisualTreeHelper.GetChildrenCount(parent) - 1; i >= 0; i--)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            var presenter = child as ComponentPresenter;
            var settings = presenter?.Settings;
            if ((presenter == null || settings?.Settings is IComponentContainerSettings)
                && FindComponentAtPoint(child, point, out plane) is { } nested)
            {
                return nested;
            }

            if (settings != null && presenter is { IsContentHitTestVisible: true, Visibility: Visibility.Visible }
                && presenter.ActualWidth > 0 && presenter.ActualHeight > 0
                && ViewModel.CanSelectOnCanvas(settings)
                && ContainsViewportPoint(presenter, point, out plane))
            {
                return presenter;
            }
        }

        plane = null;
        return null;
    }

    private ComponentPresenter ResolveComponentPresenter(ComponentPresenter source)
    {
        var target = source;
        var preferredDepth = ViewModel.PreferredNestedComponentDepth;
        for (DependencyObject? current = source; current != null && current is not LayerPresenter; current = VisualTreeHelper.GetParent(current))
        {
            if (current is not ComponentPresenter { Settings: { } settings } presenter)
            {
                continue;
            }

            target = presenter;
            if (preferredDepth != null && ViewModel.FindItem(settings)?.Depth == preferredDepth)
            {
                break;
            }
        }

        return target;
    }

    private static bool IsControlPressed(PointerRoutedEventArgs args) => (args.KeyModifiers & VirtualKeyModifiers.Control) != 0;

    private static bool IsShiftPressed(PointerRoutedEventArgs args) => (args.KeyModifiers & VirtualKeyModifiers.Shift) != 0;

    private string GetTopLeftHandleName(bool scaleMode) => scaleMode ? "左上角调整缩放" : "左上角调整尺寸";
    private string GetTopRightHandleName(bool scaleMode) => scaleMode ? "右上角调整缩放" : "右上角调整尺寸";
    private string GetBottomLeftHandleName(bool scaleMode) => scaleMode ? "左下角调整缩放" : "左下角调整尺寸";
    private string GetBottomRightHandleName(bool scaleMode) => scaleMode ? "右下角调整缩放" : "右下角调整尺寸";

    private Point ConstrainMove(PointerRoutedEventArgs args, Point point)
    {
        if ((args.KeyModifiers & VirtualKeyModifiers.Shift) == 0)
        {
            return point;
        }

        var (x, y) = SceneLayoutEditing.ConstrainToDominantAxis(_dragStart.X, _dragStart.Y, point.X, point.Y);
        return new Point(x, y);
    }

    private void OnCanvasRightTapped(object sender, RightTappedRoutedEventArgs args)
    {
        if (ViewModel.ActiveTab != SceneEditorTab.Components)
        {
            return;
        }

        var control = _window != null
            && (_window.CoreWindow.GetKeyState(VirtualKey.Control) & CoreVirtualKeyStates.Down) != 0;
        var presenter = ResolveComponentPresenterAtPoint(args.GetPosition(SceneViewport), control);
        if (presenter?.Settings is not { } settings)
        {
            return;
        }

        ViewModel.Select(settings);
        GetContextMenu("TreeContextMenu").ShowAt(SceneViewport, args.GetPosition(SceneViewport));
        args.Handled = true;
    }

    private void OnCanvasDragOver(object sender, DragEventArgs args)
    {
        if (HandleFileDragOver(args))
        {
            return;
        }

        if (ViewModel.ActiveTab != SceneEditorTab.Components || !TryGetDraggedModel(out var model))
        {
            return;
        }

        var point = args.GetPosition(SceneViewport);
        if (ResolveCanvasDrop(point, model) == null)
        {
            return;
        }

        args.AcceptedOperation = DataPackageOperation.Copy;
        args.DragUIOverride.Caption = _draggedLibraryItem?.Name ?? _draggedTreeItem?.Title ?? "";
        args.Handled = true;
    }

    private void OnCanvasDrop(object sender, DragEventArgs args)
    {
        if (IsFileDrag(args))
        {
            OnMediaFileDrop(SceneViewport, args);
            return;
        }

        if (!TryGetDraggedModel(out var model))
        {
            return;
        }

        if (DropOnCanvas(args.GetPosition(SceneViewport), model))
        {
            ClearDragPayload();
            args.Handled = true;
        }
    }

    private bool DropOnCanvas(Point point, object model)
    {
        if (ResolveCanvasDrop(point, model) is not { } target)
        {
            return false;
        }

        var excluded = ReferenceEquals(_draggedTreeItem?.Parent, target.Parent) ? _draggedTreeItem?.Model : null;
        if (ToPanelPoint(target.Panel, point) is not { } panelPoint)
        {
            return false;
        }

        var index = GetInsertionIndex(target.Panel, panelPoint, excluded);
        TryAction(() =>
        {
            ComponentSettings? component = null;
            if (_draggedLibraryItem is { } info)
            {
                component = ViewModel.AddComponent(info, target.Parent, index);
            }
            else if (_draggedTreeItem is { } item)
            {
                if (MoveItemToCanvas(item, target, index))
                {
                    component = item.Model as ComponentSettings;
                }
            }

            if (component != null)
            {
                ApplyCanvasDropPosition(component, target.Panel, panelPoint);
            }
        });
        return true;
    }

    private void ApplyCanvasDropPosition(ComponentSettings component, Panel panel, Point point)
    {
        SceneLayoutEditing.ApplyDropPosition(component, panel, point);
        if (panel is Grid && SceneLayoutEditing.GetLayout(component, create: false) is { IsAutoAlignment: true }
            && ViewModel.FindItem(component)?.Parent is { } parent)
        {
            _pendingDropAlignments[component] = parent.Model;
        }
    }

    private void AlignPendingDrops()
    {
        if (!_loaded)
        {
            _pendingDropAlignments.Clear();
            return;
        }

        foreach (var (component, parent) in _pendingDropAlignments.ToArray())
        {
            if (!ReferenceEquals(ViewModel.FindItem(component)?.Parent?.Model, parent))
            {
                _pendingDropAlignments.Remove(component);
                continue;
            }

            if (FindModelPresenter(component) is not ComponentPresenter { IsLoaded: true, ActualWidth: > 0, ActualHeight: > 0 } presenter)
            {
                continue;
            }

            _pendingDropAlignments.Remove(component);
            if (FindParent<Panel>(VisualTreeHelper.GetParent(presenter)) is { } panel)
            {
                var area = GetLayoutArea(panel, presenter);
                var layoutBounds = SceneLayoutEditing.GetLayoutBounds(presenter, panel, area);
                var bounds = new Rect(area.X + layoutBounds.X, area.Y + layoutBounds.Y, layoutBounds.Width, layoutBounds.Height);
                SceneLayoutEditing.AlignDropPosition(component, panel, bounds);
            }
        }
    }

    private bool TryGetDraggedModel(out object model)
    {
        if (_draggedTreeItem?.Model is { } treeModel)
        {
            model = treeModel;
            return true;
        }

        if (_draggedLibraryItem != null)
        {
            model = LibraryDragPlaceholder;
            return true;
        }

        model = LibraryDragPlaceholder;
        return false;
    }

    private void TryMoveOnCanvas(ComponentSettings settings, Point point)
    {
        var item = ViewModel.FindItem(settings);
        if (item == null || ResolveCanvasDrop(point, item.Model) is not { } target)
        {
            return;
        }

        var excluded = ReferenceEquals(item.Parent, target.Parent) ? item.Model : null;
        if (ToPanelPoint(target.Panel, point) is { } panelPoint)
        {
            MoveItemToCanvas(item, target, GetInsertionIndex(target.Panel, panelPoint, excluded));
        }
    }

    private bool MoveItemToCanvas(
        SceneTreeItem item,
        (SceneTreeItem Parent, Panel Panel) target,
        int index)
    {
        if (!ReferenceEquals(ViewModel.FindItem(item.Model), item))
        {
            return false;
        }

        if (ReferenceEquals(item.Parent, target.Parent)
            && !SceneLayoutEditing.ReordersChildrenOnCanvasDrop(target.Panel))
        {
            return true;
        }

        return ViewModel.MoveItem(item, target.Parent, index);
    }

    private (SceneTreeItem Parent, Panel Panel)? ResolveCanvasDrop(Point point, object movingModel)
    {
        if (!new Rect(0, 0, SceneViewport.ActualWidth, SceneViewport.ActualHeight).Contains(point)
            || (ViewModel.IsFixedCanvasActive && !_artboardRect.Contains(point)))
        {
            return null;
        }

        var layer = ViewModel.GetCanvasLayer(movingModel);
        if (layer == null || !layer.IsEffectivelyVisible || layer.IsEffectivelyLocked)
        {
            return null;
        }

        SceneTreeItem? best = null;
        var bestDepth = -1;
        var bestArea = double.MaxValue;
        foreach (var item in ViewModel.GetAllItems())
        {
            if (!SceneEditorViewModel.IsInCanvasLayer(item, layer)
                || !item.IsEffectivelyVisible
                || item.IsEffectivelyLocked
                || !SceneHierarchyEditing.CanAccept(item.Model, movingModel)
                || FindModelPresenter(item.Model) is not { Visibility: Visibility.Visible, ActualWidth: > 0, ActualHeight: > 0 } presenter)
            {
                continue;
            }

            if (!ContainsViewportPoint(presenter, point, out var plane))
            {
                continue;
            }

            var bounds = GetViewportGeometry(presenter, plane);
            var area = bounds.Width * bounds.Height;
            var depth = item.Depth;
            if (depth > bestDepth || depth == bestDepth && area <= bestArea)
            {
                best = item;
                bestDepth = depth;
                bestArea = area;
            }
        }

        if (best != null)
        {
            return FindLayoutPanel(best) is { } bestPanel ? (best, bestPanel) : null;
        }

        if (SceneHierarchyEditing.CanAccept(layer.Model, movingModel)
            && FindLayoutPanel(layer) is { } fallbackPanel)
        {
            return (layer, fallbackPanel);
        }

        return null;
    }

    private Panel? FindLayoutPanel(SceneTreeItem item)
    {
        var presenter = FindModelPresenter(item.Model);
        var layout = presenter == null
            ? null
            : FindVisual(presenter, element => element is ItemsControl { ItemsPanelRoot: not null }) as ItemsControl;
        return layout?.ItemsPanelRoot;
    }

    private Point? ToPanelPoint(Panel panel, Point point)
    {
        if (!HasProjection(panel))
        {
            return TransformPoint(TryGetTransform(SceneViewport, panel), point);
        }

        if (CapturePlane(panel) is not { } plane || !plane.TryInverse(out var inverse))
        {
            return null;
        }

        var local = inverse.Map(point);
        return double.IsFinite(local.X) && double.IsFinite(local.Y) ? local : null;
    }

    private static int GetInsertionIndex(Panel panel, Point point, object? excluded)
    {
        var children = panel.Children
            .OfType<ComponentPresenter>()
            .Where(child => child.Settings != null && !ReferenceEquals(child.Settings, excluded))
            .ToArray();
        if (children.Length == 0)
        {
            return 0;
        }

        var bounds = children
            .Select(child =>
            {
                var rect = TryGetPanelBounds(child, panel) ?? new Rect();
                return (rect.X, rect.Y, rect.Width, rect.Height);
            })
            .ToArray();
        bool? horizontal = panel switch
        {
            StackPanel stack => stack.Orientation == Orientation.Horizontal,
            CommunityToolkit.WinUI.Controls.WrapPanel wrap => wrap.Orientation == Orientation.Horizontal,
            _ => null
        };
        return SceneLayoutEditing.GetInsertionIndex(
            bounds, point.X, point.Y, horizontal,
            wrap: panel is CommunityToolkit.WinUI.Controls.WrapPanel);
    }

    private void ReorderStack(Point point)
    {
        if (_dragPanel == null)
        {
            return;
        }

        if (ToPanelPoint(_dragPanel, point) is { } panelPoint)
        {
            ViewModel.MoveSelectionTo(GetInsertionIndex(_dragPanel, panelPoint, ViewModel.SelectedModel));
        }
    }

    private static Rect GetLayoutArea(Panel panel, FrameworkElement child)
        => SceneLayoutEditing.GetLayoutArea(panel, Grid.GetRow(child), Grid.GetColumn(child),
            Grid.GetRowSpan(child), Grid.GetColumnSpan(child));

    private static GeneralTransform? TryGetTransform(UIElement from, UIElement to)
    {
        try
        {
            return from.TransformToVisual(to);
        }
        catch
        {
            return null;
        }
    }

    private static Point TransformPoint(GeneralTransform? transform, Point point)
    {
        if (transform == null)
        {
            return point;
        }

        try
        {
            var transformed = transform.TransformPoint(point);
            return double.IsFinite(transformed.X) && double.IsFinite(transformed.Y) ? transformed : point;
        }
        catch
        {
            return point;
        }
    }

    private void OnCanvasPointerReleased(object sender, PointerRoutedEventArgs args)
    {
        UntrackTouchPointer(args);
        if (_dragPointer == args.Pointer.PointerId)
        {
            if (_dragChanged && _dragMode == CanvasDragMode.Move && _dragPresenter?.Settings is { } settings)
            {
                TryMoveOnCanvas(settings, ConstrainMove(args, args.GetCurrentPoint(SceneViewport).Position));
            }

            EndDrag();
            args.Handled = true;
        }
    }

    private void OnCanvasDragCanceled(object sender, PointerRoutedEventArgs args)
    {
        UntrackTouchPointer(args);
        if (_dragPointer == args.Pointer.PointerId)
        {
            EndDrag();
            args.Handled = true;
        }
    }

    private void EndDrag()
    {
        var wasPan = _dragMode == CanvasDragMode.Pan;
        _dragPointer = null;
        _dragMode = CanvasDragMode.None;
        _dragLayout = null;
        _dragTransform = null;
        _projectedDrag = null;
        _axisDrag = null;
        _resizeViewportToLocal = null;
        _panelProjection = null;
        _viewportToProjectedPanel = null;
        _resizeLinearInverse = null;
        _dragPanel = null;
        _dragViewportToPanel = null;
        _dragPanelToViewport = BrushEditorMatrix.Identity;
        _dragSnapSiblings = [];
        _canSnapResize = false;
        _dragChanged = false;
        ViewModel.ClearAlignmentGuides();
        if (_dragPresenter != null)
        {
            _dragPresenter.IsHitTestVisible = _dragPresenterHitTestVisible;
            _dragPresenter = null;
        }

        SceneViewport.ReleasePointerCaptures();
        if (wasPan)
        {
            UpdateCanvasCursor();
        }
    }

    private void OnViewportLayoutUpdated(object? sender, object args)
    {
        RefreshFeatureEditorTargets();
        AlignPendingDrops();
        if (!_selectionPending)
        {
            UpdateSelectionGeometry();
        }
    }

    private void InvalidateSelectionGeometry()
    {
        ViewModel.HasSelectionBounds = false;
        _lastSelectionQuad = null;
        ScheduleSelectionGeometryUpdate();
    }

    private void ScheduleSelectionGeometryUpdate()
    {
        _selectionPending = true;
        SetOutlineRendering(true);
    }

    private void UpdateSelectionGeometry()
    {
        var selected = ViewModel.SelectedItem;
        var target = ViewModel.ShowComponents && ViewModel.CanEditSelection && selected is { IsEffectivelyVisible: true }
            ? FindSelectedPresenter()
            : null;
        // 图层的动态倾斜位于模板内部，选框应跟随实际旋转的内容平面。
        if (target is LayerPresenter { Visibility: Visibility.Visible } layer
            && layer.Decorators.GetOrderedEntriesSnapshot()
                .FirstOrDefault(entry => entry.Priority == DecoratorPriorities.Parallax3D)?.Element is FrameworkElement content)
        {
            target = content;
        }

        if (target == null || target.Visibility != Visibility.Visible || target.ActualWidth <= 0 || target.ActualHeight <= 0)
        {
            ViewModel.HasSelectionBounds = false;
            _lastSelectionQuad = null;
            return;
        }

        var transform = target is ComponentPresenter ? GetActiveTransform() : null;
        SceneSelectionGeometry geometry;
        var mode = _observedTransformControl?.HandleMode ?? TransformHandleMode.None;
        if (HasProjection(target))
        {
            if (SceneProjection.TryCapture(target, SceneViewport, out var plane, out var outer))
            {
                geometry = ProjectedGeometry(target, plane, transform);
                if (mode != TransformHandleMode.None && transform is Transform3DFeatureSettings three)
                {
                    AxisHandles.Update(TransformHandleLayout.Create(mode, three, target.ActualWidth, target.ActualHeight, outer));
                }
            }
            else if (mode != TransformHandleMode.None && transform is Transform3DFeatureSettings collapsed)
            {
                // 侧视或零缩放时平面无法反算，仍保留三轴手柄以便拖回。
                var handles = TransformHandleLayout.Create(mode, collapsed, target.ActualWidth, target.ActualHeight, outer);
                geometry = new SceneSelectionGeometry(handles.Origin.X, handles.Origin.Y, 0, 0);
                AxisHandles.Update(handles);
            }
            else
            {
                ViewModel.HasSelectionBounds = false;
                _lastSelectionQuad = null;
                return;
            }
        }
        else
        {
            var targetToViewport = SceneTransformEditing.FromGeneralTransform(TryGetTransform(target, SceneViewport));
            BrushEditorMatrix? panelToViewport = null;
            if (target is ComponentPresenter && FindParent<Panel>(VisualTreeHelper.GetParent(target)) is { } panel)
            {
                panelToViewport = SceneTransformEditing.FromGeneralTransform(TryGetTransform(panel, SceneViewport));
            }

            geometry = SceneTransformEditing.ComputeSelectionGeometry(
                target.ActualWidth, target.ActualHeight, targetToViewport, panelToViewport, transform);
        }
        ViewModel.SelectionGeometry = geometry;
        UpdateSelectionOutline(geometry);
        ViewModel.CanResizeSelection = selected is { Model: ComponentSettings component, IsEffectivelyLocked: false }
            && SceneLayoutEditing.CanEditLayout(component);
        ViewModel.CanEditTransform = selected is { Model: ComponentSettings transformComponent, IsEffectivelyLocked: false }
            && SceneTransformEditing.CanEditTransform(transformComponent);
        ViewModel.HasSelectionBounds = true;
    }

    private void UpdateSelectionOutline(SceneSelectionGeometry geometry)
    {
        var quad = (geometry.TopLeft, geometry.TopRight, geometry.BottomRight, geometry.BottomLeft);
        if (_lastSelectionQuad == quad)
        {
            return;
        }

        _lastSelectionQuad = quad;
        SelectionOutline.Points = OutlinePoints(geometry);
    }

    private static PointCollection OutlinePoints(SceneSelectionGeometry geometry) =>
        new() { geometry.TopLeft, geometry.TopRight, geometry.BottomRight, geometry.BottomLeft };

    private bool HasProjection(FrameworkElement element)
    {
        for (DependencyObject? current = element; current != null && current != SceneViewport;
             current = VisualTreeHelper.GetParent(current))
        {
            if (current is UIElement { Transform3D: not null })
            {
                return true;
            }
        }

        return false;
    }

    private ScenePlane? CapturePlane(FrameworkElement element) =>
        SceneProjection.TryCapture(element, SceneViewport, out var plane, out _) ? plane : null;

    private bool ContainsViewportPoint(FrameworkElement element, Point point, out ScenePlane? plane)
    {
        plane = null;
        if (!HasProjection(element))
        {
            return GetSceneViewportBounds(element).Contains(point);
        }

        plane = CapturePlane(element);
        return plane?.Contains(point, element.ActualWidth, element.ActualHeight) == true;
    }

    private SceneSelectionGeometry GetViewportGeometry(FrameworkElement element, ScenePlane? plane)
    {
        if (plane is { } projected)
        {
            return ProjectedGeometry(element, projected, null);
        }

        var bounds = GetSceneViewportBounds(element);
        return new SceneSelectionGeometry(bounds.X, bounds.Y, bounds.Width, bounds.Height);
    }

    private static SceneSelectionGeometry ProjectedGeometry(FrameworkElement target, ScenePlane plane,
        TransformSettingsBase? transform)
    {
        var width = target.ActualWidth;
        var height = target.ActualHeight;
        var projection = transform is TransformFeatureSettings && target is ComponentPresenter presenter
            ? SceneTransformEditing.GetProjection(presenter.Settings)
            : null;
        var input = ProjectedTransformDrag.InputPlane(transform, projection, width, height);
        var pivot = new Point((transform?.OriginX ?? 0.5) * width, (transform?.OriginY ?? 0.5) * height);
        var origin = input.TryInverse(out var inverse) ? inverse.Then(plane).Map(pivot) : plane.Map(pivot);
        if (!double.IsFinite(origin.X) || !double.IsFinite(origin.Y))
        {
            origin = plane.Map(new Point(width / 2, height / 2));
        }

        return SceneTransformEditing.FromCorners(plane.Map(new Point()), plane.Map(new Point(width, 0)),
            plane.Map(new Point(width, height)), plane.Map(new Point(0, height)), origin);
    }

    private Rect GetSceneViewportBounds(FrameworkElement element)
        => element.TransformToVisual(SceneViewport).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));

    private FrameworkElement? FindSelectedPresenter() => FindVisual(
        EditorPresenter,
        element => element switch
        {
            ComponentPresenter component => ReferenceEquals(component.Settings, ViewModel.SelectedModel),
            LayerPresenter layer => ReferenceEquals(layer.Layer, ViewModel.SelectedModel),
            _ => false
        });

    private FrameworkElement? FindModelPresenter(object model) => FindVisual(EditorPresenter, element => element switch
    {
        ComponentPresenter component => ReferenceEquals(component.Settings, model),
        LayerPresenter layer => ReferenceEquals(layer.Layer, model),
        _ => false
    });

    private static FrameworkElement? FindVisual(DependencyObject parent, Func<FrameworkElement, bool> predicate)
    {
        if (parent is FrameworkElement element && predicate(element))
        {
            return element;
        }

        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var found = FindVisual(VisualTreeHelper.GetChild(parent, i), predicate);
            if (found != null)
            {
                return found;
            }
        }

        return null;
    }

    private static T? FindParent<T>(DependencyObject? child)
        where T : DependencyObject
    {
        while (child != null)
        {
            if (child is T match)
            {
                return match;
            }

            child = VisualTreeHelper.GetParent(child);
        }

        return null;
    }

    private static T? FindData<T>(DependencyObject? child)
        where T : class
    {
        while (child != null)
        {
            if (child is FrameworkElement { DataContext: T data })
            {
                return data;
            }

            child = VisualTreeHelper.GetParent(child);
        }

        return null;
    }

    private void OnEditorKeyDown(CoreWindow sender, KeyEventArgs args)
    {
        if (!_loaded)
        {
            return;
        }

        if (EditorDrawer.IsDrawerOpen)
        {
            if (args.VirtualKey == VirtualKey.Escape)
            {
                EditorDrawer.IsDrawerOpen = false;
                args.Handled = true;
            }
            return;
        }

        if (args.VirtualKey == VirtualKey.Escape && _treePointer != null)
        {
            ClearTreePointer();
            args.Handled = true;
            return;
        }

        var control = (sender.GetKeyState(VirtualKey.Control) & CoreVirtualKeyStates.Down) != 0;
        if (control && args.VirtualKey == VirtualKey.S)
        {
            args.Handled = true;
            TryAction(SaveNow);
            return;
        }

        if (TryHandleViewportKeyDown(sender, args))
        {
            return;
        }

        if (args.VirtualKey == VirtualKey.Delete && !IsTextEditing() && !HasOpenPopup())
        {
            EndDrag();
            TryAction(ViewModel.DeleteSelection);
            args.Handled = true;
        }
    }

    private void SaveNow()
    {
        _scenes.FlushPending();
        ViewModel.RefreshSaveStatus();
    }

    private static bool IsTextEditing() => FocusManager.GetFocusedElement() is TextBox or RichEditBox or PasswordBox or AutoSuggestBox or Microsoft.UI.Xaml.Controls.NumberBox;

    private bool HasOpenPopup() => _window != null && VisualTreeHelper.GetOpenPopups(_window).Count > 0;

    private void OnPreviewClick(object sender, RoutedEventArgs args)
    {
        if (!_loaded || ViewModel.Scene is not { } scene)
        {
            return;
        }

        EndDrag();
        ClearHover();
        _scenes.FlushPending();
        TryAction(() => Frame.Navigate(typeof(ScenePreviewPage), scene.SceneId, new Windows.UI.Xaml.Media.Animation.SuppressNavigationTransitionInfo()));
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

    private ToastMessage ShowMessage(string title, string message, InfoBarSeverity severity = InfoBarSeverity.Error)
    {
        return this.ShowToastRef(new ToastMessage(title, message)
        {
            Severity = severity,
            AutoClose = false
        });
    }

    private enum CanvasDragMode
    {
        None,
        Axis,
        Move,
        Resize,
        Scale,
        Rotate,
        Origin,
        Pan
    }
}
