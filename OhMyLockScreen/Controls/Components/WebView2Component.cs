using System.ComponentModel;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using OhMyLockScreen.Helpers.UI;
using OhMyLockScreen.Models.Scene;
using OhMyLockScreen.Shared.Abstractions.Controls.Scene;
using OhMyLockScreen.Shared.Attributes.Scene;
using OhMyLockScreen.Shared.Controls.Scene;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Automation.Peers;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;

namespace OhMyLockScreen.Controls.Components;

[ComponentInfo(Id, "网页（WebView2）", FluentIcons.Common.Icon.Globe, "显示指定地址的网页。")]
[ComponentDefaultFeatures(typeof(WebView2ComponentDefaults))]
public sealed class WebView2Component : ComponentBase<WebView2ComponentSettings>
{
    public const string Id = "omls.components.webView2";

    private static readonly TimeSpan DomInputProbeInterval = TimeSpan.FromMilliseconds(250);

    private const string DomInputProbeScript = """
        (() => {
            try {
                let el = document.activeElement;
                while (el) {
                    if (el.shadowRoot && el.shadowRoot.activeElement) {
                        el = el.shadowRoot.activeElement;
                        continue;
                    }
                    if (el.tagName === 'IFRAME') {
                        try {
                            const doc = el.contentDocument;
                            if (doc && doc.activeElement && doc.activeElement !== doc.body) {
                                el = doc.activeElement;
                                continue;
                            }
                        } catch {
                            break;
                        }
                    }
                    break;
                }
                if (!el) return false;
                if (el.isContentEditable) return true;
                const tag = el.tagName;
                if (tag === 'TEXTAREA') return !el.disabled && !el.readOnly;
                if (tag === 'INPUT') {
                    const type = (el.type || 'text').toLowerCase();
                    const nonText = ['button', 'submit', 'reset', 'checkbox', 'radio', 'range', 'color', 'file', 'image', 'hidden'];
                    return !el.disabled && !el.readOnly && nonText.indexOf(type) === -1;
                }
                const role = (el.getAttribute && el.getAttribute('role') || '').toLowerCase();
                return role === 'textbox' || role === 'searchbox' || role === 'combobox';
            } catch {
                return false;
            }
        })()
        """;

    private readonly ILogger<WebView2Component> _logger;
    private readonly CoreDispatcher _dispatcher;
    private readonly Window _window;
    private readonly WebView2SecurityState _securityState = new();
    private readonly PointerEventHandler _pointerEnteredHandler;
    private readonly PointerEventHandler _pointerPressedHandler;
    private readonly PointerEventHandler _pointerReleasedHandler;
    private readonly PointerEventHandler _pointerExitedHandler;
    private readonly KeyEventHandler _previewKeyDownHandler;
    private readonly KeyEventHandler _keyDownHandler;
    private readonly TypedEventHandler<UIElement, CharacterReceivedRoutedEventArgs> _characterReceivedHandler;

    private WebView2ComponentSettings? _observedSettings;
    private WebView2? _webView;
    private WebView2SecurityOverlay? _securityOverlay;
    private ScenePresenter? _scenePresenter;
    private DispatcherTimer? _inputProbeTimer;
    private InputPane? _inputPane;
    private string? _requestedAddress;
    private bool _allowsInteraction;
    private bool _initializing;
    private bool _loaded;
    private bool _isWebViewFocused;
    private bool _isProbingDomInput;
    private bool _updatingOverlayPosition;
    private (double ViewportWidth, double ViewportHeight, SecurityRect WebBounds, bool InputWarning, bool InteractionWarning)? _lastOverlaySnapshot;

    public WebView2Component(ILogger<WebView2Component> logger)
    {
        _logger = logger;
        _dispatcher = Dispatcher;
        _window = Window.Current;
        _pointerEnteredHandler = OnInteractivePointerEntered;
        _pointerPressedHandler = OnInteractivePointerPressed;
        _pointerReleasedHandler = OnInteractivePointerReleased;
        _pointerExitedHandler = OnInteractivePointerExited;
        _previewKeyDownHandler = OnInteractiveKeyDown;
        _keyDownHandler = OnInteractiveKeyDown;
        _characterReceivedHandler = OnInteractiveCharacterReceived;

        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        IsHitTestVisible = false;
        IsEnabled = false;
        IsTabStop = false;
        Loaded += OnLoaded;
        Unloaded += (_, _) =>
        {
            if (!IsLoaded)
            {
                Deactivate();
            }
        };
    }

    protected override void OnSettingsChanged()
    {
        if (_loaded)
        {
            ObserveSettings(Settings);
            ApplySettings();
        }
    }

    protected override void OnIsEditingChanged()
    {
        if (_loaded && _observedSettings?.AllowInteraction == true)
        {
            ApplySettings();
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        _window.Closed += OnWindowClosed;
        OnSettingsChanged();
    }

    private void OnWindowClosed(object sender, CoreWindowEventArgs args) => Deactivate();

    private void Deactivate()
    {
        if (!_loaded)
        {
            return;
        }

        _loaded = false;
        _window.Closed -= OnWindowClosed;
        ObserveSettings(null);
        RemoveWebView();
    }

    private void ObserveSettings(WebView2ComponentSettings? settings)
    {
        if (_observedSettings != null)
        {
            _observedSettings.PropertyChanged -= OnComponentSettingsChanged;
        }

        _observedSettings = settings;
        if (settings != null)
        {
            settings.PropertyChanged += OnComponentSettingsChanged;
        }
    }

    private async void OnComponentSettingsChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is not (nameof(Settings.Uri) or nameof(Settings.AllowInteraction) or null or ""))
        {
            return;
        }

        try
        {
            if (_dispatcher.HasThreadAccess)
            {
                ApplyCurrentSettings();
            }
            else
            {
                await _dispatcher.RunAsync(CoreDispatcherPriority.Normal, ApplyCurrentSettings);
            }
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "无法更新网页组件设置");
        }

        void ApplyCurrentSettings()
        {
            if (_loaded && ReferenceEquals(sender, _observedSettings))
            {
                ApplySettings();
            }
        }
    }

    private void ApplySettings()
    {
        var allowsInteraction = !IsEditing && _observedSettings?.AllowInteraction == true;
        if (allowsInteraction != _allowsInteraction)
        {
            // A WebView2 automation peer is cached for the lifetime of its control.
            RemoveWebView();
            _allowsInteraction = allowsInteraction;
            IsEnabled = allowsInteraction;
            IsHitTestVisible = allowsInteraction;
        }

        ApplyAddress();
    }

    private void ApplyAddress()
    {
        var address = WebView2ComponentSettings.ParseAddress(_observedSettings?.Uri);
        if (address == null)
        {
            RemoveWebView();
            return;
        }

        if (_webView == null)
        {
            try
            {
                var view = _allowsInteraction ? new WebView2() : new DisplayWebView();
                Content = view;
                _webView = view;
                _initializing = true;
                if (_allowsInteraction)
                {
                    AttachSecurityOverlay(view, address);
                }

                _ = InitializeAsync(view);
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "无法创建网页组件");
                RemoveWebView();
            }
        }
        else if (!_initializing && _requestedAddress != address.AbsoluteUri)
        {
            Navigate(_webView, address);
        }
    }

    private async Task InitializeAsync(WebView2 view)
    {
        Exception? initializationError = null;
        try
        {
            await view.EnsureCoreWebView2Async();
        }
        catch (Exception exception)
        {
            initializationError = exception;
        }

        try
        {
            if (_dispatcher.HasThreadAccess)
            {
                CompleteInitialization(view, initializationError);
            }
            else
            {
                await _dispatcher.RunAsync(CoreDispatcherPriority.Normal,
                    () => CompleteInitialization(view, initializationError));
            }
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "无法完成网页组件初始化");
        }
    }

    private void CompleteInitialization(WebView2 view, Exception? initializationError)
    {
        if (!ReferenceEquals(view, _webView))
        {
            CloseWebView(view);
            return;
        }

        _initializing = false;
        if (initializationError != null || view.CoreWebView2 is not { } core)
        {
            _logger.LogError(initializationError, "无法初始化网页组件，请检查 WebView2 运行时");
            RemoveWebView();
            return;
        }

        if (WebView2ComponentSettings.ParseAddress(_observedSettings?.Uri) is not { } address)
        {
            RemoveWebView();
            return;
        }

        try
        {
            ConfigureBrowser(core, view);
            view.NavigationCompleted += OnNavigationCompleted;
            view.CoreProcessFailed += OnCoreProcessFailed;
            Navigate(view, address);
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "无法配置网页组件");
            RemoveWebView();
        }
    }

    private void ConfigureBrowser(CoreWebView2 core, WebView2 view)
    {
        var settings = core.Settings;
        settings.AreDefaultContextMenusEnabled = false;
        settings.AreBrowserAcceleratorKeysEnabled = false;
        settings.AreDefaultScriptDialogsEnabled = false;
        settings.AreDevToolsEnabled = false;
        settings.AreHostObjectsAllowed = false;
        settings.IsWebMessageEnabled = false;
        settings.IsZoomControlEnabled = false;
        settings.IsPinchZoomEnabled = false;

        core.NavigationStarting += (_, args) =>
        {
            var nextAddress = WebView2ComponentSettings.ParseAddress(args.Uri);
            args.Cancel = nextAddress == null;
            if (!args.Cancel && ReferenceEquals(view, _webView) && _allowsInteraction)
            {
                UpdateSecurityAddress(nextAddress);
            }
        };
        core.SourceChanged += (_, _) =>
        {
            if (ReferenceEquals(view, _webView) && _allowsInteraction)
            {
                UpdateSecurityAddress(WebView2ComponentSettings.ParseAddress(core.Source));
            }
        };
        core.NewWindowRequested += (_, args) => args.Handled = true;
        core.LaunchingExternalUriScheme += (_, args) => args.Cancel = true;
        core.PermissionRequested += (_, args) => args.State = CoreWebView2PermissionState.Deny;
        core.BasicAuthenticationRequested += (_, args) => args.Cancel = true;
        core.ClientCertificateRequested += (_, args) =>
        {
            args.Cancel = true;
            args.Handled = true;
        };
        core.DownloadStarting += (_, args) =>
        {
            args.Handled = true;
            args.Cancel = true;
        };
    }

    private void Navigate(WebView2 view, Uri address)
    {
        try
        {
            _requestedAddress = address.AbsoluteUri;
            if (_allowsInteraction)
            {
                UpdateSecurityAddress(address);
            }

            view.CoreWebView2.Navigate(address.AbsoluteUri);
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "无法导航到网页组件的配置地址");
            RemoveWebView();
        }
    }

    private void OnNavigationCompleted(WebView2 sender, CoreWebView2NavigationCompletedEventArgs args)
    {
        if (!args.IsSuccess && args.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
        {
            _logger.LogWarning("网页组件加载失败：{WebErrorStatus}", args.WebErrorStatus);
        }

        if (ReferenceEquals(sender, _webView) && _allowsInteraction)
        {
            if (sender.CoreWebView2 is { } core
                && WebView2ComponentSettings.ParseAddress(core.Source) is { } currentAddress)
            {
                UpdateSecurityAddress(currentAddress);
            }

            if (_isWebViewFocused)
            {
                _ = ProbeDomInputStateAsync(sender);
            }
        }
    }

    private void OnCoreProcessFailed(WebView2 sender, CoreWebView2ProcessFailedEventArgs args)
    {
        _logger.LogWarning("网页组件进程失败：{ProcessFailedKind}", args.ProcessFailedKind);
        if (args.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited)
        {
            RemoveWebView();
        }
    }

    private void RemoveWebView()
    {
        var view = _webView;
        var initializing = _initializing;
        DetachSecurityOverlay(view);
        _webView = null;
        _requestedAddress = null;
        _initializing = false;
        Content = null;
        // WinUI can still create a controller after Close if initialization is pending.
        if (view != null && !initializing)
        {
            CloseWebView(view);
        }
    }

    private void CloseWebView(WebView2 view)
    {
        view.NavigationCompleted -= OnNavigationCompleted;
        view.CoreProcessFailed -= OnCoreProcessFailed;
        try
        {
            view.Close();
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "无法关闭网页组件");
        }
    }

    private void AttachSecurityOverlay(WebView2 view, Uri initialAddress)
    {
        DetachSecurityOverlay(null);
        _securityState.Reset();
        _securityState.UpdateAddress(initialAddress);

        var overlay = new WebView2SecurityOverlay();
        overlay.SetHost(_securityState.CurrentHost);
        overlay.Acknowledged += OnSecurityWarningAcknowledged;
        overlay.ExitLockScreenRequested += OnSecurityExitLockScreenRequested;
        overlay.InputWarningClosed += OnSecurityInputWarningClosed;
        _securityOverlay = overlay;

        view.AddHandler(PointerEnteredEvent, _pointerEnteredHandler, handledEventsToo: true);
        view.AddHandler(PointerPressedEvent, _pointerPressedHandler, handledEventsToo: true);
        view.AddHandler(PointerReleasedEvent, _pointerReleasedHandler, handledEventsToo: true);
        view.AddHandler(PointerExitedEvent, _pointerExitedHandler, handledEventsToo: true);
        view.AddHandler(PreviewKeyDownEvent, _previewKeyDownHandler, handledEventsToo: true);
        view.AddHandler(KeyDownEvent, _keyDownHandler, handledEventsToo: true);
        view.CharacterReceived += _characterReceivedHandler;
        view.GotFocus += OnWebViewGotFocus;
        view.LostFocus += OnWebViewLostFocus;

        SizeChanged += OnBoundsChanged;
        LayoutUpdated += OnOverlayLayoutUpdated;
        _window.SizeChanged += OnWindowSizeChanged;

        _scenePresenter = FindAncestorScenePresenter(this);
        if (_scenePresenter != null)
        {
            _scenePresenter.DismissalStarted += OnSceneDismissalStarted;
        }

        _lastOverlaySnapshot = null;
        UpdateSecurityOverlayPosition(force: true);
    }

    private void DetachSecurityOverlay(WebView2? view)
    {
        StopDomInputProbe();
        _isWebViewFocused = false;
        _lastOverlaySnapshot = null;

        if (view != null)
        {
            view.RemoveHandler(PointerEnteredEvent, _pointerEnteredHandler);
            view.RemoveHandler(PointerPressedEvent, _pointerPressedHandler);
            view.RemoveHandler(PointerReleasedEvent, _pointerReleasedHandler);
            view.RemoveHandler(PointerExitedEvent, _pointerExitedHandler);
            view.RemoveHandler(PreviewKeyDownEvent, _previewKeyDownHandler);
            view.RemoveHandler(KeyDownEvent, _keyDownHandler);
            view.CharacterReceived -= _characterReceivedHandler;
            view.GotFocus -= OnWebViewGotFocus;
            view.LostFocus -= OnWebViewLostFocus;
        }

        SizeChanged -= OnBoundsChanged;
        LayoutUpdated -= OnOverlayLayoutUpdated;
        _window.SizeChanged -= OnWindowSizeChanged;

        if (_scenePresenter != null)
        {
            _scenePresenter.DismissalStarted -= OnSceneDismissalStarted;
            _scenePresenter = null;
        }

        if (_securityOverlay is { } overlay)
        {
            _securityOverlay = null;
            overlay.Acknowledged -= OnSecurityWarningAcknowledged;
            overlay.ExitLockScreenRequested -= OnSecurityExitLockScreenRequested;
            overlay.InputWarningClosed -= OnSecurityInputWarningClosed;
            overlay.Close();
        }

        _securityState.Reset();
    }

    private void UpdateSecurityAddress(Uri? address)
    {
        if (_securityOverlay == null)
        {
            return;
        }

        if (_securityState.UpdateAddress(address))
        {
            _securityOverlay.SetHost(_securityState.CurrentHost);
            SyncSecurityOverlayState(animateInteractionWarning: true);
        }
    }

    private void SyncSecurityOverlayState(bool animateInteractionWarning)
    {
        if (_securityOverlay == null)
        {
            return;
        }

        _securityOverlay.SetInteractionWarningVisible(_securityState.IsInteractionWarningVisible, animateInteractionWarning);
        _securityOverlay.SetInputWarningVisible(_securityState.IsInputWarningVisible);
        UpdateSecurityOverlayPosition(force: true);
    }

    private void OnInteractivePointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (_securityOverlay == null || !_allowsInteraction)
        {
            return;
        }

        if (_securityState.OnPointerEnteredOrPressed())
        {
            SyncSecurityOverlayState(animateInteractionWarning: true);
        }
    }

    private void OnInteractivePointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_securityOverlay == null || !_allowsInteraction)
        {
            return;
        }

        if (_securityState.OnPointerEnteredOrPressed())
        {
            // 触摸点击首次进入可交互区域时拦截本次点击，避免用户未看到警告前误触网页内容。
            e.Handled = true;
            SyncSecurityOverlayState(animateInteractionWarning: true);
        }
    }

    private void OnInteractivePointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_allowsInteraction && _webView is { } view)
        {
            _ = ProbeDomInputStateAsync(view);
        }
    }

    private void OnInteractivePointerExited(object sender, PointerRoutedEventArgs e)
    {
        _securityState.OnPointerExited();
    }

    private void OnInteractiveKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (!_allowsInteraction || _securityOverlay == null || IsIgnoredSecurityKey(e.Key))
        {
            return;
        }

        if (_securityState.OnKeyboardInputReceived())
        {
            SyncSecurityOverlayState(animateInteractionWarning: false);
        }
    }

    private void OnInteractiveCharacterReceived(UIElement sender, CharacterReceivedRoutedEventArgs args)
    {
        if (!_allowsInteraction || _securityOverlay == null)
        {
            return;
        }

        if (_securityState.OnKeyboardInputReceived())
        {
            SyncSecurityOverlayState(animateInteractionWarning: false);
        }
    }

    private void OnWebViewGotFocus(object sender, RoutedEventArgs e)
    {
        if (!_allowsInteraction || _webView is not { } view)
        {
            return;
        }

        _isWebViewFocused = true;
        StartDomInputProbe();
        _ = ProbeDomInputStateAsync(view);
    }

    private void OnWebViewLostFocus(object sender, RoutedEventArgs e)
    {
        _isWebViewFocused = false;
        StopDomInputProbe();
        if (_securityState.OnFocusLost())
        {
            SyncSecurityOverlayState(animateInteractionWarning: false);
        }
    }

    private void StartDomInputProbe()
    {
        if (_inputProbeTimer == null)
        {
            _inputProbeTimer = new DispatcherTimer { Interval = DomInputProbeInterval };
            _inputProbeTimer.Tick += OnInputProbeTimerTick;
        }

        if (!_inputProbeTimer.IsEnabled)
        {
            _inputProbeTimer.Start();
        }

        if (_inputPane == null)
        {
            try
            {
                _inputPane = InputPane.GetForCurrentView();
                _inputPane.Showing += OnInputPaneShowing;
            }
            catch
            {
                _inputPane = null;
            }
        }
    }

    private void StopDomInputProbe()
    {
        if (_inputProbeTimer != null)
        {
            _inputProbeTimer.Stop();
            _inputProbeTimer.Tick -= OnInputProbeTimerTick;
            _inputProbeTimer = null;
        }

        if (_inputPane != null)
        {
            _inputPane.Showing -= OnInputPaneShowing;
            _inputPane = null;
        }
    }

    private void OnInputPaneShowing(InputPane sender, InputPaneVisibilityEventArgs args)
    {
        if (_isWebViewFocused && _allowsInteraction && _securityState.OnInputStateChanged(true))
        {
            SyncSecurityOverlayState(animateInteractionWarning: false);
        }
    }

    private void OnInputProbeTimerTick(object? sender, object e)
    {
        if (_isWebViewFocused && _allowsInteraction && _webView is { } view)
        {
            _ = ProbeDomInputStateAsync(view);
        }
    }

    private async Task ProbeDomInputStateAsync(WebView2 view)
    {
        if (_isProbingDomInput || !_loaded || !_allowsInteraction || !ReferenceEquals(view, _webView))
        {
            return;
        }

        if (view.CoreWebView2 is not { } core)
        {
            return;
        }

        _isProbingDomInput = true;
        try
        {
            var result = await core.ExecuteScriptAsync(DomInputProbeScript);
            if (!_loaded || !_allowsInteraction || !ReferenceEquals(view, _webView))
            {
                return;
            }

            var isInputActive = string.Equals(result?.Trim(), "true", StringComparison.OrdinalIgnoreCase);
            if (_securityState.OnInputStateChanged(isInputActive))
            {
                SyncSecurityOverlayState(animateInteractionWarning: false);
            }
        }
        catch
        {
            // 导航切换或进程重启期间探针脚本可能被取消，忽略瞬态错误。
        }
        finally
        {
            _isProbingDomInput = false;
        }
    }

    private void OnSecurityWarningAcknowledged(object? sender, EventArgs e)
    {
        if (_securityState.AcknowledgeInteractionWarning())
        {
            SyncSecurityOverlayState(animateInteractionWarning: true);
        }
    }

    private void OnSecurityExitLockScreenRequested(object? sender, EventArgs e)
    {
        var presenter = _scenePresenter ?? FindAncestorScenePresenter(this);
        DetachSecurityOverlay(_webView);
        presenter?.RequestDismissal();
    }

    private void OnSecurityInputWarningClosed(object? sender, EventArgs e)
    {
        if (_securityState.DismissInputWarning())
        {
            SyncSecurityOverlayState(animateInteractionWarning: false);
        }
    }

    private void OnSceneDismissalStarted(object? sender, EventArgs e)
    {
        DetachSecurityOverlay(_webView);
    }

    private void OnBoundsChanged(object sender, SizeChangedEventArgs e) => UpdateSecurityOverlayPosition(force: false);

    private void OnWindowSizeChanged(object sender, WindowSizeChangedEventArgs e) => UpdateSecurityOverlayPosition(force: true);

    private void OnOverlayLayoutUpdated(object? sender, object e) => UpdateSecurityOverlayPosition(force: false);

    private void UpdateSecurityOverlayPosition(bool force)
    {
        if (_updatingOverlayPosition || _securityOverlay == null)
        {
            return;
        }

        if (!_loaded || !_allowsInteraction || _scenePresenter?.IsDismissing == true
            || Visibility != Visibility.Visible || ActualWidth <= 0 || ActualHeight <= 0)
        {
            _securityOverlay.HidePopup();
            _lastOverlaySnapshot = null;
            return;
        }

        var root = FindVisualRoot(this);
        if (root == null || root.ActualWidth <= 0 || root.ActualHeight <= 0)
        {
            _securityOverlay.HidePopup();
            _lastOverlaySnapshot = null;
            return;
        }

        Rect transformed;
        try
        {
            transformed = TransformToVisual(root).TransformBounds(new Rect(0, 0, ActualWidth, ActualHeight));
        }
        catch
        {
            _securityOverlay.HidePopup();
            _lastOverlaySnapshot = null;
            return;
        }

        var webBounds = new SecurityRect(transformed.X, transformed.Y, transformed.Width, transformed.Height);
        var snapshot = (root.ActualWidth, root.ActualHeight, webBounds,
            _securityState.IsInputWarningVisible, _securityState.IsInteractionWarningVisible);

        if (!force && _lastOverlaySnapshot == snapshot)
        {
            return;
        }

        _updatingOverlayPosition = true;
        try
        {
            _lastOverlaySnapshot = snapshot;
            _securityOverlay.UpdatePosition(root, webBounds);
        }
        finally
        {
            _updatingOverlayPosition = false;
        }
    }

    private static bool IsIgnoredSecurityKey(VirtualKey key) => key is VirtualKey.Tab
        or VirtualKey.Shift or VirtualKey.LeftShift or VirtualKey.RightShift
        or VirtualKey.Control or VirtualKey.LeftControl or VirtualKey.RightControl
        or VirtualKey.Menu or VirtualKey.LeftMenu or VirtualKey.RightMenu
        or VirtualKey.LeftWindows or VirtualKey.RightWindows;

    private static FrameworkElement? FindVisualRoot(DependencyObject element)
    {
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362)
            && element is UIElement uiElement
            && uiElement.XamlRoot?.Content is FrameworkElement xamlRootContent)
        {
            return xamlRootContent;
        }

        FrameworkElement? root = null;
        for (DependencyObject? current = element; current != null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is FrameworkElement frameworkElement)
            {
                root = frameworkElement;
            }
        }

        return root ?? Window.Current?.Content as FrameworkElement;
    }

    private static ScenePresenter? FindAncestorScenePresenter(DependencyObject element)
    {
        for (DependencyObject? current = element; current != null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is ScenePresenter presenter)
            {
                return presenter;
            }
        }

        return null;
    }

    private sealed class DisplayWebView : WebView2
    {
        public DisplayWebView()
        {
            IsHitTestVisible = false;
            IsEnabled = false;
            IsTabStop = false;
            AllowDrop = false;
            GettingFocus += (_, args) => args.TryCancel();
        }

        protected override AutomationPeer OnCreateAutomationPeer() => null!;
    }
}
