using Microsoft.Extensions.Logging;
using OhMyLockScreen.Core;
using OhMyLockScreen.Models.Editor;
using OhMyLockScreen.Services.Editor;
using OhMyLockScreen.Shared.Abstractions.Controls;
using OhMyLockScreen.Shared.Services.Registry;
using OhMyLockScreen.Views;
using OhMyLockScreen.Views.Editor;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Navigation;

namespace OhMyLockScreen;

public sealed partial class SceneEditorPage
{
    private EditorPanelSession? _panelSession;
    private IDisposable? _debugPanelSubscription;
    private Window? _sessionWindow;
    private Frame? _sessionFrame;

    private SceneTreePanel? ActiveTree => _panelSession?.TryGet("omls.tree") as SceneTreePanel;
    private ComponentLibraryPanel? ActiveLibrary => _panelSession?.TryGet("omls.library") as ComponentLibraryPanel;
    private InspectorPanel? ActiveInspector => _panelSession?.TryGet("omls.inspector") as InspectorPanel;
    private JsDriverPanel? ActiveDriverPanel => _panelSession?.TryGet(JsDriverPanel.PanelId) as JsDriverPanel;

    private void InitializeDock()
    {
        ComponentPanels.InsetsChanged += UpdatePanelViewport;
        ComponentPanels.LayoutChanged += layout => _settings.Settings.EditorDockLayout = layout;
        ComponentPanels.PanelFailed += ShowError;
        AddHandler(PointerPressedEvent, new PointerEventHandler(OnDockPointerPressed), true);
        AddHandler(PointerReleasedEvent, new PointerEventHandler(OnDockPointerReleased), true);
        AddHandler(PointerCanceledEvent, new PointerEventHandler(OnDockPointerReleased), true);
        GotFocus += OnDockFocusChanged;
    }

    private void OnSceneOpening(object? sender, EventArgs args) => EndPanelSession();
    private void OnSceneOpened(object? sender, EventArgs args) => BeginPanelSession();

    private void BeginPanelSession()
    {
        _sessionWindow = Window.Current;
        _sessionWindow.Closed += OnSessionWindowClosed;
        _sessionFrame = Frame;
        _sessionFrame.Navigated += OnSessionNavigated;
        _panelSession = new EditorPanelSession(IAppHost.Host!.Services, ViewModel);
        var layout = _settings.Settings.EditorDockLayout?.Snapshot() ?? new EditorDockLayout();
        ComponentPanels.Bind(IAppHost.GetRequiredService<EditorPanelRegistry>(), layout, ResolveEditorPanel);
        if (ViewModel.ShowComponents)
        {
            ComponentPanels.OpenPanels();
        }
    }

    private EditorPanelPageBase ResolveEditorPanel(string id)
    {
        var session = _panelSession ?? throw new InvalidOperationException("编辑会话已结束。");
        if (session.TryGet(id) is { } existing)
        {
            if (existing is InspectorPanel cached)
            {
                cached.RefreshInspector();
            }
            return existing;
        }

        var page = session.GetOrCreate(id);
        switch (page)
        {
            case SceneTreePanel tree:
                tree.Attach(this);
                break;
            case ComponentLibraryPanel library:
                library.Attach(this);
                break;
            case InspectorPanel inspector:
                inspector.Attach(this);
                break;
            case JsDriverPanel drivers:
                drivers.Attach(ViewModel);
                break;
            case ErrorListPanel errors:
                errors.Attach(ViewModel, ComponentPanels);
                break;
        }

        return page;
    }

    private void OnSessionWindowClosed(object sender, CoreWindowEventArgs args) => CloseEditor();

    private void CloseEditor()
    {
        try
        {
            DetachView();
        }
        finally
        {
            EndPanelSession();
            EditorPresenter.Scene = null;
            _viewModel = null;
        }
    }

    private void OnSessionNavigated(object sender, NavigationEventArgs args)
    {
        if (ReferenceEquals(args.Content, this))
        {
            return;
        }

        // 设置和全屏预览在同一返回栈上，页面 Unloaded 并不代表编辑会话结束。
        if (args.Content is ApplicationSettingsPage or ScenePreviewPage or EasterPage
            && _sessionFrame!.BackStack.Any(entry => entry.SourcePageType == typeof(SceneEditorPage)))
        {
            _panelSession?.Pause();
            return;
        }

        CloseEditor();
    }

    private void EndPanelSession()
    {
        if (_sessionWindow != null)
        {
            _sessionWindow.Closed -= OnSessionWindowClosed;
            _sessionWindow = null;
        }
        if (_sessionFrame != null)
        {
            _sessionFrame.Navigated -= OnSessionNavigated;
            _sessionFrame = null;
        }

        if (_panelSession is not { } session)
        {
            return;
        }

        try
        {
            ClearDragPayload();
            ComponentPanels.Unbind();
            // 作用域中的异步依赖可能在线程池上继续释放，先在窗口线程解除内置页的 XAML 引用。
            ActiveDriverPanel?.Detach(ViewModel);
            (session.TryGet(ErrorListPanel.PanelId) as ErrorListPanel)?.Detach();
            ActiveTree?.Detach();
            ActiveLibrary?.Detach();
            ActiveInspector?.Detach();
        }
        finally
        {
            _panelSession = null;
            _ = ReleaseSessionAsync(session);
        }
    }

    private static async Task ReleaseSessionAsync(EditorPanelSession session)
    {
        try
        {
            await session.DisposeAsync();
        }
        catch (Exception exception)
        {
            IAppHost.TryGetService<ILogger<SceneEditorPage>>()?.LogError(exception, "释放编辑器面板失败");
        }
    }

    private void OnDockPointerPressed(object sender, PointerRoutedEventArgs args)
    {
        if (_loaded && ViewModel.ShowComponents && !EditorDrawer.IsDrawerOpen)
        {
            var source = args.OriginalSource as DependencyObject;
            if (FindParent<Canvas>(source) == ResizeOverlay || FindParent<Controls.Editor.TransformHandles3D>(source) != null)
            {
                return;
            }
            ComponentPanels.TrackPointer(source);
        }
    }

    private void OnDockPointerReleased(object sender, PointerRoutedEventArgs args)
    {
        if (_loaded && ViewModel.ShowComponents)
        {
            ComponentPanels.FinishPointer();
        }
    }

    internal void FinishPanelDrop(DependencyObject target)
    {
        ComponentPanels.TrackPointer(target);
        ComponentPanels.FinishPointer();
    }

    private void OnDockFocusChanged(object sender, RoutedEventArgs args)
    {
        // 搜索下拉框关闭时，XAML 会暂时把焦点交给根抽屉，不能因此收起未固定的属性窗格。
        if (ReferenceEquals(args.OriginalSource, EditorDrawer) && ActiveInspector?.IsRevealingSearchResult == true) return;
        if (_loaded && ViewModel.ShowComponents && !EditorDrawer.IsDrawerOpen && !HasOpenPopup())
        {
            ComponentPanels.TrackFocus(args.OriginalSource as DependencyObject);
        }
    }
}
