using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using OhMyLockScreen.Helpers.UI;
using OhMyLockScreen.Models.Scene;
using OhMyLockScreen.Services.WebView;
using OhMyLockScreen.Shared.Abstractions.Controls.Scene;
using OhMyLockScreen.Core.Abstractions.Services.Audio;
using OhMyLockScreen.Shared.Abstractions.Services.Media;
using OhMyLockScreen.Shared.Attributes.Scene;
using OhMyLockScreen.Shared.Controls.Scene;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Core;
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
public sealed class WebView2Component : ComponentBase<WebView2ComponentSettings>, IComponentLoadState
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
    private readonly WebPackageCacheService _webPackageCache;
    private readonly IAudioSpectrumService? _audioSpectrum;
    private readonly IMediaStateService? _mediaState;
    private readonly TimeProvider _timeProvider;
    private readonly CoreDispatcher _dispatcher;
    private readonly Window _window;
    private readonly WebView2SecurityState _securityState = new();
    private readonly WallpaperEngineAudioAdapter _wallpaperAudioAdapter = new();
    private readonly WallpaperEngineMediaAdapter _wallpaperMediaAdapter = new();
    private readonly Stopwatch _wallpaperAudioClock = new();
    private readonly PointerEventHandler _pointerEnteredHandler;
    private readonly PointerEventHandler _pointerPressedHandler;
    private readonly PointerEventHandler _pointerReleasedHandler;
    private readonly PointerEventHandler _pointerExitedHandler;
    private readonly KeyEventHandler _previewKeyDownHandler;
    private readonly KeyEventHandler _keyDownHandler;
    private readonly TypedEventHandler<UIElement, CharacterReceivedRoutedEventArgs> _characterReceivedHandler;

    private WebView2ComponentSettings? _observedSettings;
    private WebView2? _webView;
    private ulong? _navigationId;
    private TaskCompletionSource<bool>? _navigationCompletion;
    private ResolvedWebTarget? _activeTarget;
    private WallpaperEngineProjectInfo? _wallpaperProject;
    private CancellationTokenSource? _sessionCts;
    private WebView2SecurityOverlay? _securityOverlay;
    private ScenePresenter? _scenePresenter;
    private ScenePresenter? _lifecycleScenePresenter;
    private DispatcherTimer? _inputProbeTimer;
    private DispatcherTimer? _wallpaperAudioTimer;
    private IDisposable? _wallpaperAudioLease;
    private InputPane? _inputPane;
    private string? _requestedAddress;
    private TimeSpan _lastWallpaperAudioFrame;
    private long _visibilityCallbackToken;
    private int _mediaRefreshQueued;
    private int _wallpaperBridgeGeneration;
    private MediaListenerFlags _registeredMediaListeners;
    private bool _allowsInteraction;
    private bool _initializing;
    private bool _loaded;
    private bool _isWebViewFocused;
    private bool _isProbingDomInput;
    private bool _updatingOverlayPosition;
    private bool _isOnVirtualOrigin;
    private bool _pageRegisteredAudioListener;
    private bool _mediaSubscribed;
    private bool _windowVisible = true;
    private bool _appSuspended;
    private bool _sceneDismissing;
    private bool? _lastReportedWallpaperPaused;
    private (double ViewportWidth, double ViewportHeight, SecurityRect WebBounds, bool InputWarning, bool InteractionWarning)? _lastOverlaySnapshot;

    Task<bool> IComponentLoadState.LoadCompletion => _navigationCompletion?.Task ?? Task.FromResult(false);

    // Wallpaper Engine 在 window.load 后才派发初始属性，给脚本和首帧绘制留出时间。
    TimeSpan IComponentLoadState.ScreenshotDelay => TimeSpan.FromMilliseconds(500);

    public WebView2Component(
        ILogger<WebView2Component> logger,
        WebPackageCacheService webPackageCache,
        IAudioSpectrumService? audioSpectrum = null,
        IMediaStateService? mediaState = null,
        TimeProvider? timeProvider = null)
    {
        _logger = logger;
        _webPackageCache = webPackageCache;
        _audioSpectrum = audioSpectrum;
        _mediaState = mediaState;
        _timeProvider = timeProvider ?? TimeProvider.System;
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

    protected override void OnBlobUriConverterChanged()
    {
        if (_loaded && _observedSettings?.SourceMode == WebView2SourceMode.LocalPackage)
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
        _windowVisible = _window.Visible;
        _appSuspended = false;
        _sceneDismissing = false;
        _window.Closed += OnWindowClosed;
        _window.VisibilityChanged += OnWindowVisibilityChanged;
        CoreApplication.Suspending += OnApplicationSuspending;
        CoreApplication.Resuming += OnApplicationResuming;
        _visibilityCallbackToken = RegisterPropertyChangedCallback(VisibilityProperty, OnComponentVisibilityChanged);
        _lifecycleScenePresenter = FindAncestorScenePresenter(this);
        if (_lifecycleScenePresenter != null)
        {
            _sceneDismissing = _lifecycleScenePresenter.IsDismissing;
            _lifecycleScenePresenter.DismissalStarted += OnLifecycleSceneDismissalStarted;
            _lifecycleScenePresenter.DesktopVisibilityChanged += OnDesktopVisibilityChanged;
        }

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
        _window.VisibilityChanged -= OnWindowVisibilityChanged;
        CoreApplication.Suspending -= OnApplicationSuspending;
        CoreApplication.Resuming -= OnApplicationResuming;
        if (_visibilityCallbackToken != 0)
        {
            UnregisterPropertyChangedCallback(VisibilityProperty, _visibilityCallbackToken);
            _visibilityCallbackToken = 0;
        }

        if (_lifecycleScenePresenter != null)
        {
            _lifecycleScenePresenter.DismissalStarted -= OnLifecycleSceneDismissalStarted;
            _lifecycleScenePresenter.DesktopVisibilityChanged -= OnDesktopVisibilityChanged;
            _lifecycleScenePresenter = null;
        }

        ObserveSettings(null);
        RemoveWebView();
    }

    private void ObserveSettings(WebView2ComponentSettings? settings)
    {
        if (_observedSettings != null)
        {
            _observedSettings.PropertyChanged -= OnComponentSettingsChanged;
            _observedSettings.WallpaperEnginePropertyUpdated -= OnWallpaperEnginePropertyUpdated;
        }

        _observedSettings = settings;
        if (settings != null)
        {
            settings.PropertyChanged += OnComponentSettingsChanged;
            settings.WallpaperEnginePropertyUpdated += OnWallpaperEnginePropertyUpdated;
        }
    }

    private async void OnComponentSettingsChanged(object? sender, PropertyChangedEventArgs args)
    {
        var propertyName = args.PropertyName;
        if (propertyName is nameof(Settings.WallpaperEngineFpsLimit) or nameof(Settings.WallpaperEngineLanguage))
        {
            await DispatchOnUiThreadAsync(() =>
            {
                if (_loaded && ReferenceEquals(sender, _observedSettings))
                {
                    PushWallpaperEngineGeneralProperties();
                }
            }, "无法同步壁纸常规设置");
            return;
        }

        if (propertyName is nameof(Settings.WallpaperEngineProperties) or nameof(Settings.WallpaperEngineFileProperties))
        {
            if (sender is WebView2ComponentSettings { IsUpdatingWallpaperEngineProperty: true })
            {
                return;
            }

            // 若外部（如 MCP 脚本）直接替换了属性字典而非调用辅助方法，在此同步全量属性。
            await DispatchOnUiThreadAsync(() =>
            {
                if (_loaded && ReferenceEquals(sender, _observedSettings))
                {
                    PushWallpaperEngineUserProperties(onlyPropertyKey: null);
                }
            }, "无法同步壁纸自定义属性");
            return;
        }

        if (propertyName is not (
            nameof(Settings.SourceMode)
            or nameof(Settings.Uri)
            or nameof(Settings.PackageBlobId)
            or nameof(Settings.PackageFileName)
            or nameof(Settings.EntryFile)
            or nameof(Settings.AllowInteraction)
            or nameof(Settings.WallpaperEngineLifecycleMode)
            or null
            or ""))
        {
            return;
        }

        await DispatchOnUiThreadAsync(() =>
        {
            if (_loaded && ReferenceEquals(sender, _observedSettings))
            {
                ApplySettings();
            }
        }, "无法更新网页组件设置");
    }

    private async void OnWallpaperEnginePropertyUpdated(object? sender, WallpaperEnginePropertyChangedEventArgs args)
    {
        await DispatchOnUiThreadAsync(() =>
        {
            if (_loaded && ReferenceEquals(sender, _observedSettings))
            {
                PushWallpaperEngineUserProperties(args.IsReset ? null : args.PropertyKey);
            }
        }, "无法推送壁纸属性更新");
    }

    private async Task DispatchOnUiThreadAsync(Action action, string errorMessage)
    {
        try
        {
            if (_dispatcher.HasThreadAccess)
            {
                action();
            }
            else
            {
                await _dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => action());
            }
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "{Message}", errorMessage);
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

    private ResolvedWebTarget? ResolveTarget()
    {
        if (_observedSettings is not { } settings)
        {
            return null;
        }

        if (settings.SourceMode == WebView2SourceMode.Website)
        {
            var address = WebView2ComponentSettings.ParseAddress(settings.Uri);
            return address == null
                ? null
                : new ResolvedWebTarget(
                    WebView2SourceMode.Website,
                    address,
                    null,
                    null,
                    null,
                    null,
                    null,
                    WallpaperEngineLifecycleMode.Screensaver);
        }

        if (ComponentNodeId == Guid.Empty
            || string.IsNullOrWhiteSpace(settings.PackageBlobId)
            || BlobUriConverter?.ResolveFilePath(settings.PackageBlobId) is not { } zipPath
            || WebView2ComponentSettings.NormalizeEntryPath(settings.EntryFile) is not { } entryFile
            || WebView2ComponentSettings.BuildLocalPackageEntryUri(ComponentNodeId, entryFile) is not { } entryUri)
        {
            return null;
        }

        return new ResolvedWebTarget(
            WebView2SourceMode.LocalPackage,
            entryUri,
            WebView2ComponentSettings.BuildVirtualHost(ComponentNodeId),
            zipPath,
            settings.PackageBlobId.Trim().ToLowerInvariant(),
            entryFile,
            WebView2ComponentSettings.FormatLocalDisplayHost(settings.PackageFileName),
            settings.WallpaperEngineLifecycleMode);
    }

    private static bool RequiresWebViewRecreation(ResolvedWebTarget? previous, ResolvedWebTarget next)
    {
        if (previous == null)
        {
            return false;
        }

        if (previous.SourceMode != next.SourceMode)
        {
            return true;
        }

        if (next.SourceMode == WebView2SourceMode.LocalPackage)
        {
            return !string.Equals(previous.ZipBlobId, next.ZipBlobId, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(previous.VirtualHost, next.VirtualHost, StringComparison.OrdinalIgnoreCase)
                || previous.LifecycleMode != next.LifecycleMode;
        }

        return false;
    }

    private void ApplyAddress()
    {
        var target = ResolveTarget();
        if (target == null)
        {
            RemoveWebView();
            return;
        }

        if (_webView != null && RequiresWebViewRecreation(_activeTarget, target))
        {
            RemoveWebView();
        }

        _activeTarget = target;
        if (_webView == null)
        {
            try
            {
                var view = _allowsInteraction ? new WebView2() : new DisplayWebView();
                Content = view;
                _webView = view;
                _navigationCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
                _sessionCts?.Cancel();
                _sessionCts?.Dispose();
                _sessionCts = new CancellationTokenSource();
                _initializing = true;
                if (_allowsInteraction)
                {
                    AttachSecurityOverlay(view, target.EntryUri);
                }

                _ = InitializeAsync(view, target, _sessionCts.Token);
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "无法创建网页组件");
                RemoveWebView();
            }
        }
        else if (!_initializing)
        {
            if (_allowsInteraction && _webView.CoreWebView2 is { } core
                && WebView2ComponentSettings.ParseAddress(core.Source) is { } currentAddress)
            {
                UpdateSecurityAddress(currentAddress);
            }

            if (_requestedAddress != target.EntryUri.AbsoluteUri)
            {
                Navigate(_webView, target.EntryUri);
            }
        }
    }

    private async Task InitializeAsync(WebView2 view, ResolvedWebTarget initialTarget, CancellationToken cancellationToken)
    {
        Exception? initializationError = null;
        WallpaperEngineProjectInfo? wallpaperProject = null;
        try
        {
            await WebView2Initialization.EnsureAsync(view, cancellationToken: cancellationToken);
            if (initialTarget.SourceMode == WebView2SourceMode.LocalPackage
                && !cancellationToken.IsCancellationRequested)
            {
                var inspection = await Task.Run(
                    () => _webPackageCache.GetOrInspect(initialTarget.ZipFilePath!, initialTarget.ZipBlobId!),
                    cancellationToken);
                wallpaperProject = inspection.WallpaperEngineProject;
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception exception)
        {
            initializationError = exception;
        }

        try
        {
            if (_dispatcher.HasThreadAccess)
            {
                await CompleteInitializationAsync(view, initializationError, wallpaperProject, cancellationToken);
            }
            else
            {
                await _dispatcher.RunAsync(CoreDispatcherPriority.Normal,
                    () => _ = CompleteInitializationAsync(view, initializationError, wallpaperProject, cancellationToken));
            }
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "无法完成网页组件初始化");
        }
    }

    private async Task CompleteInitializationAsync(
        WebView2 view,
        Exception? initializationError,
        WallpaperEngineProjectInfo? wallpaperProject,
        CancellationToken cancellationToken)
    {
        if (!ReferenceEquals(view, _webView) || cancellationToken.IsCancellationRequested)
        {
            CloseWebView(view);
            return;
        }

        if (initializationError != null || view.CoreWebView2 is not { } core)
        {
            _initializing = false;
            _logger.LogError(initializationError, "无法初始化网页组件，请检查 WebView2 运行时");
            RemoveWebView();
            return;
        }

        if (ResolveTarget() is not { } target)
        {
            _initializing = false;
            RemoveWebView();
            return;
        }

        _activeTarget = target;
        try
        {
            var isWallpaperEngine = target.SourceMode == WebView2SourceMode.LocalPackage && wallpaperProject != null;
            _wallpaperProject = isWallpaperEngine ? wallpaperProject : null;
            _isOnVirtualOrigin = isWallpaperEngine;
            _lastReportedWallpaperPaused = null;

            ConfigureBrowser(core, view, target, isWallpaperEngine, cancellationToken);
            view.NavigationCompleted += OnNavigationCompleted;
            view.CoreProcessFailed += OnCoreProcessFailed;

            if (isWallpaperEngine && wallpaperProject != null)
            {
                var currentSettings = _observedSettings;
                var effectiveLanguage = WallpaperEngineLanguageMapper.ResolveLanguageCode(currentSettings?.WallpaperEngineLanguage);
                var effectivePropsJson = WallpaperEnginePropertySerializer.BuildEffectivePropertiesJson(wallpaperProject, currentSettings);
                var initiallyPaused = IsEffectivelyPaused;
                _lastReportedWallpaperPaused = initiallyPaused;
                var runtimeConfig = new WallpaperEngineRuntimeConfig(
                    VirtualHost: target.VirtualHost,
                    LifecycleMode: target.LifecycleMode,
                    FpsLimit: currentSettings?.WallpaperEngineFpsLimit ?? WebView2ComponentSettings.DefaultWallpaperEngineFpsLimit,
                    LanguageCode: effectiveLanguage,
                    InitiallyPaused: initiallyPaused,
                    EffectivePropertiesJson: effectivePropsJson);
                var shimScript = WallpaperEngineShimScriptBuilder.BuildInitScript(wallpaperProject, runtimeConfig);
                await core.AddScriptToExecuteOnDocumentCreatedAsync(shimScript);
                if (!ReferenceEquals(view, _webView) || !_loaded || cancellationToken.IsCancellationRequested)
                {
                    CloseWebView(view);
                    return;
                }
            }

            _initializing = false;
            Navigate(view, target.EntryUri);
            if (isWallpaperEngine)
            {
                UpdateWallpaperEngineAudioState();
            }
        }
        catch (Exception exception)
        {
            _initializing = false;
            _logger.LogError(exception, "无法配置网页组件");
            RemoveWebView();
        }
    }

    private void ConfigureBrowser(
        CoreWebView2 core,
        WebView2 view,
        ResolvedWebTarget target,
        bool enableWallpaperEngineBridge,
        CancellationToken cancellationToken)
    {
        var settings = core.Settings;
        settings.AreDefaultContextMenusEnabled = false;
        settings.AreBrowserAcceleratorKeysEnabled = false;
        settings.AreDefaultScriptDialogsEnabled = false;
        settings.AreDevToolsEnabled = false;
        settings.AreHostObjectsAllowed = false;
        // 仅对检测到 Wallpaper Engine 的本地虚拟主机启用受限 WebMessage，普通网站与非 WE 本地网页始终禁用。
        settings.IsWebMessageEnabled = enableWallpaperEngineBridge;
        settings.IsZoomControlEnabled = false;
        settings.IsPinchZoomEnabled = false;

        if (target.SourceMode == WebView2SourceMode.LocalPackage && !string.IsNullOrEmpty(target.VirtualHost))
        {
            core.AddWebResourceRequestedFilter($"https://{target.VirtualHost}/*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, args) => OnWebResourceRequested(core, view, target, args, cancellationToken);
        }

        if (enableWallpaperEngineBridge)
        {
            core.WebMessageReceived += (_, args) => OnWallpaperEngineWebMessageReceived(view, args, cancellationToken);
        }

        core.NavigationStarting += (_, args) =>
        {
            var nextAddress = WebView2ComponentSettings.ParseAddress(args.Uri);
            args.Cancel = nextAddress == null;
            if (!args.Cancel && ReferenceEquals(view, _webView))
            {
                if (_navigationId is { } previousId && previousId != args.NavigationId)
                {
                    _navigationCompletion?.TrySetResult(false);
                    _navigationCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
                }

                _navigationId = args.NavigationId;
                if (_allowsInteraction)
                {
                    UpdateSecurityAddress(nextAddress);
                }

                if (_wallpaperProject != null)
                {
                    HandleWallpaperEngineNavigation(nextAddress);
                }
            }
        };
        core.SourceChanged += (_, _) =>
        {
            if (ReferenceEquals(view, _webView))
            {
                var currentAddress = WebView2ComponentSettings.ParseAddress(core.Source);
                if (_allowsInteraction)
                {
                    UpdateSecurityAddress(currentAddress);
                }

                if (_wallpaperProject != null)
                {
                    var onVirtual = WebView2ComponentSettings.IsVirtualHost(currentAddress, ComponentNodeId);
                    if (onVirtual != _isOnVirtualOrigin)
                    {
                        _isOnVirtualOrigin = onVirtual;
                        if (!onVirtual)
                        {
                            StopWallpaperEngineLiveFeeds();
                        }
                    }
                }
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

    private void OnWebResourceRequested(
        CoreWebView2 core,
        WebView2 view,
        ResolvedWebTarget target,
        CoreWebView2WebResourceRequestedEventArgs args,
        CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(args.Request.Uri, UriKind.Absolute, out var requestUri)
            || !WebView2ComponentSettings.IsVirtualHost(requestUri, ComponentNodeId))
        {
            return;
        }

        var relativePath = WebView2ComponentSettings.TryExtractVirtualEntryPath(requestUri, ComponentNodeId);
        if (relativePath == null)
        {
            args.Response = core.Environment.CreateWebResourceResponse(
                null,
                404,
                "Not Found",
                "Content-Type: text/plain; charset=utf-8");
            return;
        }

        if (relativePath.Length == 0)
        {
            relativePath = _activeTarget?.EntryFile ?? target.EntryFile ?? WebView2ComponentSettings.DefaultEntryFile;
        }

        string? rangeHeader = null;
        try
        {
            if (args.Request.Headers.Contains("Range"))
            {
                rangeHeader = args.Request.Headers.GetHeader("Range");
            }
        }
        catch
        {
            rangeHeader = null;
        }

        if (WebView2ComponentSettings.TryParseVirtualBlobPath(relativePath, out var blobId, out var blobFileName))
        {
            ServeVirtualBlobResource(core, args, blobId, blobFileName, rangeHeader);
            return;
        }

        var deferral = args.GetDeferral();
        _ = CompleteWebResourceRequestAsync(core, view, target, args, deferral, relativePath, rangeHeader, cancellationToken);
    }

    private void ServeVirtualBlobResource(
        CoreWebView2 core,
        CoreWebView2WebResourceRequestedEventArgs args,
        string blobId,
        string blobFileName,
        string? rangeHeader)
    {
        var isAuthorizedBlob = _observedSettings?.WallpaperEngineFileProperties?.Values
            .Any(asset => string.Equals(asset.BlobId, blobId, StringComparison.OrdinalIgnoreCase)) == true;
        if (!isAuthorizedBlob)
        {
            args.Response = core.Environment.CreateWebResourceResponse(
                null,
                404,
                "Not Found",
                "Content-Type: text/plain; charset=utf-8");
            return;
        }

        var blobPath = BlobUriConverter?.ResolveFilePath(blobId);
        if (string.IsNullOrWhiteSpace(blobPath))
        {
            args.Response = core.Environment.CreateWebResourceResponse(
                null,
                404,
                "Not Found",
                "Content-Type: text/plain; charset=utf-8");
            return;
        }

        var longPath = WebPackageCacheService.ToLongPathIfNeeded(blobPath);
        if (!File.Exists(longPath))
        {
            args.Response = core.Environment.CreateWebResourceResponse(
                null,
                404,
                "Not Found",
                "Content-Type: text/plain; charset=utf-8");
            return;
        }

        try
        {
            var fileLength = new FileInfo(longPath).Length;
            var contentType = WebPackageCacheService.GetContentType(blobFileName);
            args.Response = CreateFileWebResourceResponse(core, blobPath, contentType, fileLength, rangeHeader);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "无法构造壁纸文件属性响应：{BlobId}", blobId);
            args.Response = core.Environment.CreateWebResourceResponse(
                null,
                500,
                "Internal Server Error",
                "Content-Type: text/plain; charset=utf-8");
        }
    }

    private static CoreWebView2WebResourceResponse CreateFileWebResourceResponse(
        CoreWebView2 core,
        string filePath,
        string contentType,
        long fileLength,
        string? rangeHeader)
    {
        var fileStream = new FileStream(
            WebPackageCacheService.ToLongPathIfNeeded(filePath),
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read | FileShare.Delete,
            bufferSize: 81920,
            FileOptions.RandomAccess);

        Stream responseStream = fileStream;
        try
        {
            if (WebPackageCacheService.TryParseByteRange(rangeHeader, fileLength, out var start, out var end))
            {
                var rangeLength = end - start + 1;
                responseStream = new SubRangeFileStream(fileStream, start, rangeLength);
                var headers =
                    $"Content-Type: {contentType}\r\n" +
                    $"Content-Length: {rangeLength}\r\n" +
                    $"Content-Range: bytes {start}-{end}/{fileLength}\r\n" +
                    "Accept-Ranges: bytes\r\n" +
                    "Cache-Control: no-cache";
                return core.Environment.CreateWebResourceResponse(
                    responseStream.AsRandomAccessStream(),
                    206,
                    "Partial Content",
                    headers);
            }

            var fullHeaders =
                $"Content-Type: {contentType}\r\n" +
                $"Content-Length: {fileLength}\r\n" +
                "Accept-Ranges: bytes\r\n" +
                "Cache-Control: no-cache";
            return core.Environment.CreateWebResourceResponse(
                responseStream.AsRandomAccessStream(),
                200,
                "OK",
                fullHeaders);
        }
        catch
        {
            responseStream.Dispose();
            throw;
        }
    }

    private async Task CompleteWebResourceRequestAsync(
        CoreWebView2 core,
        WebView2 view,
        ResolvedWebTarget target,
        CoreWebView2WebResourceRequestedEventArgs args,
        Deferral deferral,
        string relativePath,
        string? rangeHeader,
        CancellationToken cancellationToken)
    {
        ExtractedWebResource? extracted = null;
        try
        {
            extracted = await _webPackageCache
                .EnsureExtractedAsync(target.ZipFilePath!, target.ZipBlobId!, relativePath, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "无法从本地网页包读取资源：{Path}", relativePath);
        }

        void Respond()
        {
            try
            {
                if (!_loaded || !ReferenceEquals(view, _webView) || cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                if (extracted == null)
                {
                    args.Response = core.Environment.CreateWebResourceResponse(
                        null,
                        404,
                        "Not Found",
                        "Content-Type: text/plain; charset=utf-8");
                    return;
                }

                args.Response = CreateFileWebResourceResponse(
                    core,
                    extracted.FilePath,
                    extracted.ContentType,
                    extracted.FileLength,
                    rangeHeader);
            }
            catch (Exception exception)
            {
                _logger.LogWarning(exception, "无法构造本地网页资源响应：{Path}", relativePath);
            }
            finally
            {
                try
                {
                    deferral.Complete();
                }
                catch
                {
                }
            }
        }

        try
        {
            if (_dispatcher.HasThreadAccess)
            {
                Respond();
            }
            else
            {
                await _dispatcher.RunAsync(CoreDispatcherPriority.Normal, Respond);
            }
        }
        catch
        {
            try
            {
                deferral.Complete();
            }
            catch
            {
            }
        }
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
        if (ReferenceEquals(sender, _webView) && _navigationId == args.NavigationId)
        {
            _navigationCompletion?.TrySetResult(args.IsSuccess);
        }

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
        ResetWallpaperEngineBridge();
        DetachSecurityOverlay(view);
        _sessionCts?.Cancel();
        _sessionCts?.Dispose();
        _sessionCts = null;
        _navigationCompletion?.TrySetResult(false);
        _navigationCompletion = null;
        _navigationId = null;
        _webView = null;
        _activeTarget = null;
        _requestedAddress = null;
        _initializing = false;
        Content = null;
        // WinUI can still create a controller after Close if initialization is pending.
        if (view != null && !initializing)
        {
            CloseWebView(view);
        }
    }

    private bool IsEffectivelyPaused =>
        !_loaded || !(_lifecycleScenePresenter?.DesktopVisible ?? _windowVisible) || _appSuspended || _sceneDismissing || Visibility != Visibility.Visible;

    private void OnDesktopVisibilityChanged(object? sender, EventArgs args) => UpdateWallpaperEnginePauseState();

    private void OnWindowVisibilityChanged(object sender, VisibilityChangedEventArgs args)
    {
        _windowVisible = args.Visible;
        UpdateWallpaperEnginePauseState();
    }

    private void OnApplicationSuspending(object? sender, SuspendingEventArgs args)
    {
        _appSuspended = true;
        _ = DispatchOnUiThreadAsync(UpdateWallpaperEnginePauseState, "无法同步壁纸挂起状态");
    }

    private void OnApplicationResuming(object? sender, object args)
    {
        _appSuspended = false;
        _ = DispatchOnUiThreadAsync(UpdateWallpaperEnginePauseState, "无法同步壁纸恢复状态");
    }

    private void OnComponentVisibilityChanged(DependencyObject sender, DependencyProperty dp) =>
        UpdateWallpaperEnginePauseState();

    private void OnLifecycleSceneDismissalStarted(object? sender, EventArgs e)
    {
        _sceneDismissing = true;
        UpdateWallpaperEnginePauseState();
    }

    private void HandleWallpaperEngineNavigation(Uri? nextAddress)
    {
        var onVirtual = WebView2ComponentSettings.IsVirtualHost(nextAddress, ComponentNodeId);
        _isOnVirtualOrigin = onVirtual;
        _pageRegisteredAudioListener = false;
        _registeredMediaListeners = MediaListenerFlags.None;
        _wallpaperMediaAdapter.Reset();
        _lastReportedWallpaperPaused = null;
        StopWallpaperEngineLiveFeeds();
        if (onVirtual)
        {
            UpdateWallpaperEngineAudioState();
        }
    }

    private void OnWallpaperEngineWebMessageReceived(
        WebView2 view,
        CoreWebView2WebMessageReceivedEventArgs args,
        CancellationToken cancellationToken)
    {
        if (!_loaded || !ReferenceEquals(view, _webView) || _wallpaperProject == null || cancellationToken.IsCancellationRequested)
        {
            return;
        }

        if (!Uri.TryCreate(args.Source, UriKind.Absolute, out var sourceUri)
            || !WebView2ComponentSettings.IsVirtualHost(sourceUri, ComponentNodeId))
        {
            return;
        }

        try
        {
            using var doc = JsonDocument.Parse(args.WebMessageAsJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("type", out var typeElement)
                || typeElement.ValueKind != JsonValueKind.String)
            {
                return;
            }

            var messageType = typeElement.GetString();
            if (string.Equals(messageType, WallpaperEngineShimScriptBuilder.MessageTypeAudioListener, StringComparison.Ordinal))
            {
                var active = doc.RootElement.TryGetProperty("active", out var activeEl) && activeEl.ValueKind == JsonValueKind.True;
                _pageRegisteredAudioListener = active;
                UpdateWallpaperEngineAudioState();
            }
            else if (string.Equals(messageType, WallpaperEngineShimScriptBuilder.MessageTypeMediaListener, StringComparison.Ordinal))
            {
                if (!doc.RootElement.TryGetProperty("kind", out var kindEl) || kindEl.ValueKind != JsonValueKind.String)
                {
                    return;
                }

                var active = doc.RootElement.TryGetProperty("active", out var activeEl) && activeEl.ValueKind == JsonValueKind.True;
                var flag = kindEl.GetString() switch
                {
                    "status" => MediaListenerFlags.Status,
                    "properties" => MediaListenerFlags.Properties,
                    "thumbnail" => MediaListenerFlags.Thumbnail,
                    "playback" => MediaListenerFlags.Playback,
                    "timeline" => MediaListenerFlags.Timeline,
                    _ => MediaListenerFlags.None
                };
                if (flag == MediaListenerFlags.None)
                {
                    return;
                }

                if (active)
                {
                    _registeredMediaListeners |= flag;
                }
                else
                {
                    _registeredMediaListeners &= ~flag;
                }

                UpdateWallpaperEngineMediaState(active ? flag : MediaListenerFlags.None);
            }
        }
        catch (JsonException)
        {
        }
        catch (Exception exception)
        {
            _logger.LogDebug(exception, "处理壁纸 WebMessage 失败");
        }
    }

    private void PushWallpaperEngineGeneralProperties()
    {
        if (!CanPostToWallpaperEngine || _observedSettings is not { } settings)
        {
            return;
        }

        var language = WallpaperEngineLanguageMapper.ResolveLanguageCode(settings.WallpaperEngineLanguage);
        var message = WallpaperEngineShimScriptBuilder.BuildGeneralMessage(settings.WallpaperEngineFpsLimit, language);
        PostWallpaperEngineMessage(message);
    }

    private void PushWallpaperEngineUserProperties(string? onlyPropertyKey)
    {
        if (!CanPostToWallpaperEngine || _wallpaperProject is not { } project)
        {
            return;
        }

        var propsJson = WallpaperEnginePropertySerializer.BuildEffectivePropertiesJson(project, _observedSettings, onlyPropertyKey);
        if (propsJson == "{}")
        {
            return;
        }

        PostWallpaperEngineMessage(WallpaperEngineShimScriptBuilder.BuildUserPropertiesMessage(propsJson));
    }

    private void UpdateWallpaperEnginePauseState()
    {
        if (_wallpaperProject == null)
        {
            return;
        }

        var paused = IsEffectivelyPaused;
        if (_lastReportedWallpaperPaused != paused)
        {
            _lastReportedWallpaperPaused = paused;
            if (CanPostToWallpaperEngine)
            {
                PostWallpaperEngineMessage(WallpaperEngineShimScriptBuilder.BuildPausedMessage(paused));
            }
        }

        UpdateWallpaperEngineAudioState();
    }

    private void UpdateWallpaperEngineAudioState()
    {
        var shouldRunAudio = _loaded
            && _wallpaperProject != null
            && _isOnVirtualOrigin
            && !IsEffectivelyPaused
            && _audioSpectrum != null
            && (_pageRegisteredAudioListener || _wallpaperProject.SupportsAudioProcessing);

        if (!shouldRunAudio)
        {
            StopWallpaperEngineAudio();
            return;
        }

        if (_wallpaperAudioLease == null)
        {
            _wallpaperAudioLease = _audioSpectrum!.Acquire();
            _wallpaperAudioClock.Restart();
            _lastWallpaperAudioFrame = TimeSpan.Zero;
        }

        if (_wallpaperAudioTimer == null)
        {
            _wallpaperAudioTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1d / 30) };
            _wallpaperAudioTimer.Tick += OnWallpaperAudioTimerTick;
        }

        if (!_wallpaperAudioTimer.IsEnabled)
        {
            _wallpaperAudioTimer.Start();
        }
    }

    private void OnWallpaperAudioTimerTick(object? sender, object e)
    {
        if (!CanPostToWallpaperEngine || _audioSpectrum == null || IsEffectivelyPaused)
        {
            return;
        }

        if (!_pageRegisteredAudioListener)
        {
            return;
        }

        var now = _wallpaperAudioClock.Elapsed;
        var elapsed = now - _lastWallpaperAudioFrame;
        _lastWallpaperAudioFrame = now;
        var audioArray = _wallpaperAudioAdapter.BuildAudioArray(_audioSpectrum.State, elapsed, _timeProvider.GetUtcNow());
        PostWallpaperEngineMessage(WallpaperEngineShimScriptBuilder.BuildAudioMessage(audioArray));
    }

    private void StopWallpaperEngineAudio()
    {
        if (_wallpaperAudioTimer != null)
        {
            _wallpaperAudioTimer.Stop();
            _wallpaperAudioTimer.Tick -= OnWallpaperAudioTimerTick;
            _wallpaperAudioTimer = null;
        }

        _wallpaperAudioClock.Stop();
        _wallpaperAudioAdapter.Reset();
        _wallpaperAudioLease?.Dispose();
        _wallpaperAudioLease = null;
    }

    private void UpdateWallpaperEngineMediaState(MediaListenerFlags newlyRegistered)
    {
        var shouldSubscribe = _loaded
            && _wallpaperProject != null
            && _isOnVirtualOrigin
            && _mediaState != null
            && _registeredMediaListeners != MediaListenerFlags.None;

        if (!shouldSubscribe)
        {
            StopWallpaperEngineMedia();
            return;
        }

        if (!_mediaSubscribed)
        {
            _mediaSubscribed = true;
            _mediaState!.PropertyChanged += OnWallpaperMediaStateChanged;
        }

        if (newlyRegistered != MediaListenerFlags.None)
        {
            PublishMediaStateToWallpaper(forceFlags: newlyRegistered);
        }
    }

    private async void OnWallpaperMediaStateChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (Interlocked.Exchange(ref _mediaRefreshQueued, 1) != 0)
        {
            return;
        }

        var generation = _wallpaperBridgeGeneration;
        try
        {
            await _dispatcher.TryRunAsync(CoreDispatcherPriority.Normal, () =>
            {
                Interlocked.Exchange(ref _mediaRefreshQueued, 0);
                if (_loaded && generation == _wallpaperBridgeGeneration && _mediaSubscribed)
                {
                    PublishMediaStateToWallpaper(forceFlags: MediaListenerFlags.None);
                }
            });
        }
        catch (Exception exception)
        {
            _logger.LogDebug(exception, "无法调度壁纸媒体状态更新");
        }
        finally
        {
            Interlocked.Exchange(ref _mediaRefreshQueued, 0);
        }
    }

    private void PublishMediaStateToWallpaper(MediaListenerFlags forceFlags)
    {
        if (!CanPostToWallpaperEngine || _mediaState == null || _registeredMediaListeners == MediaListenerFlags.None)
        {
            return;
        }

        if ((forceFlags & MediaListenerFlags.Status) != 0)
        {
            PostWallpaperEngineMessage(WallpaperEngineShimScriptBuilder.BuildMediaMessage(
                WallpaperEngineShimScriptBuilder.HostEventMediaStatus,
                new WallpaperEngineMediaStatusPayload(true)));
        }

        var state = _mediaState.State;
        var now = _timeProvider.GetUtcNow();
        var diff = _wallpaperMediaAdapter.ComputeDiff(state, now, forceAll: false);

        if ((_registeredMediaListeners & MediaListenerFlags.Properties) != 0)
        {
            var payload = (forceFlags & MediaListenerFlags.Properties) != 0
                ? WallpaperEngineMediaAdapter.BuildPropertiesPayload(state)
                : diff.Properties;
            if (payload != null)
            {
                PostWallpaperEngineMessage(WallpaperEngineShimScriptBuilder.BuildMediaMessage(
                    WallpaperEngineShimScriptBuilder.HostEventMediaProperties,
                    payload));
            }
        }

        if ((_registeredMediaListeners & MediaListenerFlags.Thumbnail) != 0)
        {
            var payload = (forceFlags & MediaListenerFlags.Thumbnail) != 0
                ? WallpaperEngineMediaAdapter.BuildThumbnailPayload(state)
                : diff.Thumbnail;
            if (payload != null)
            {
                PostWallpaperEngineMessage(WallpaperEngineShimScriptBuilder.BuildMediaMessage(
                    WallpaperEngineShimScriptBuilder.HostEventMediaThumbnail,
                    payload));
            }
        }

        if ((_registeredMediaListeners & MediaListenerFlags.Playback) != 0)
        {
            var isForced = (forceFlags & MediaListenerFlags.Playback) != 0;
            var payload = isForced
                ? WallpaperEngineMediaAdapter.BuildPlaybackPayload(state)
                : diff.Playback;
            // 按官方规范：首次注册若当前未播放（STOPPED），不额外发送初始停止事件；状态实际变化时正常发送。
            if (payload != null && (!isForced || payload.State != WallpaperEngineMediaAdapter.PlaybackStopped))
            {
                PostWallpaperEngineMessage(WallpaperEngineShimScriptBuilder.BuildMediaMessage(
                    WallpaperEngineShimScriptBuilder.HostEventMediaPlayback,
                    payload));
            }
        }

        if ((_registeredMediaListeners & MediaListenerFlags.Timeline) != 0)
        {
            var isForced = (forceFlags & MediaListenerFlags.Timeline) != 0;
            var payload = isForced
                ? WallpaperEngineMediaAdapter.BuildTimelinePayload(state, now)
                : diff.Timeline;
            if (payload != null && (!isForced || state.HasSession && (payload.Duration > 0 || payload.Position > 0)))
            {
                PostWallpaperEngineMessage(WallpaperEngineShimScriptBuilder.BuildMediaMessage(
                    WallpaperEngineShimScriptBuilder.HostEventMediaTimeline,
                    payload));
            }
        }
    }

    private void StopWallpaperEngineMedia()
    {
        if (_mediaSubscribed && _mediaState != null)
        {
            _mediaState.PropertyChanged -= OnWallpaperMediaStateChanged;
        }

        _mediaSubscribed = false;
        _wallpaperMediaAdapter.Reset();
    }

    private void StopWallpaperEngineLiveFeeds()
    {
        StopWallpaperEngineAudio();
        StopWallpaperEngineMedia();
    }

    private void ResetWallpaperEngineBridge()
    {
        ++_wallpaperBridgeGeneration;
        StopWallpaperEngineLiveFeeds();
        _wallpaperProject = null;
        _isOnVirtualOrigin = false;
        _pageRegisteredAudioListener = false;
        _registeredMediaListeners = MediaListenerFlags.None;
        _lastReportedWallpaperPaused = null;
    }

    private bool CanPostToWallpaperEngine =>
        _loaded
        && !_initializing
        && _wallpaperProject != null
        && _isOnVirtualOrigin
        && _webView?.CoreWebView2 != null;

    private void PostWallpaperEngineMessage(string json)
    {
        if (!CanPostToWallpaperEngine || _webView?.CoreWebView2 is not { } core)
        {
            return;
        }

        try
        {
            core.PostWebMessageAsJson(json);
        }
        catch (Exception exception)
        {
            _logger.LogDebug(exception, "向 Wallpaper Engine 壁纸发送消息失败");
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

    private string? ResolveSecurityDisplayHost(Uri? address)
    {
        return _activeTarget is { SourceMode: WebView2SourceMode.LocalPackage, LocalDisplayHost: { } localHost }
            && WebView2ComponentSettings.IsVirtualHost(address, ComponentNodeId)
            ? localHost
            : null;
    }

    private void AttachSecurityOverlay(WebView2 view, Uri initialAddress)
    {
        DetachSecurityOverlay(null);
        _securityState.Reset();
        _securityState.UpdateAddress(initialAddress, ResolveSecurityDisplayHost(initialAddress));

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

        if (_securityState.UpdateAddress(address, ResolveSecurityDisplayHost(address)))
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

    [Flags]
    private enum MediaListenerFlags
    {
        None = 0,
        Status = 1 << 0,
        Properties = 1 << 1,
        Thumbnail = 1 << 2,
        Playback = 1 << 3,
        Timeline = 1 << 4
    }

    private sealed record ResolvedWebTarget(
        WebView2SourceMode SourceMode,
        Uri EntryUri,
        string? VirtualHost,
        string? ZipFilePath,
        string? ZipBlobId,
        string? EntryFile,
        string? LocalDisplayHost,
        WallpaperEngineLifecycleMode LifecycleMode);

    private sealed class SubRangeFileStream : Stream
    {
        private readonly FileStream _inner;
        private readonly long _offset;
        private readonly long _length;
        private long _position;
        private bool _disposed;

        public SubRangeFileStream(FileStream inner, long offset, long length)
        {
            _inner = inner;
            _offset = offset;
            _length = length;
            _inner.Seek(offset, SeekOrigin.Begin);
        }

        public override bool CanRead => !_disposed;
        public override bool CanSeek => !_disposed;
        public override bool CanWrite => false;
        public override long Length => _length;

        public override long Position
        {
            get => _position;
            set => Seek(value, SeekOrigin.Begin);
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var remaining = _length - _position;
            if (remaining <= 0)
            {
                return 0;
            }

            var toRead = (int)Math.Min(count, remaining);
            var read = _inner.Read(buffer, offset, toRead);
            _position += read;
            return read;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var next = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => _position + offset,
                SeekOrigin.End => _length + offset,
                _ => throw new ArgumentOutOfRangeException(nameof(origin))
            };
            if (next < 0)
            {
                throw new IOException("尝试定位到流开头之前。");
            }

            _position = Math.Min(next, _length);
            _inner.Seek(_offset + _position, SeekOrigin.Begin);
            return _position;
        }

        public override void Flush()
        {
        }

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (!_disposed)
            {
                _disposed = true;
                if (disposing)
                {
                    _inner.Dispose();
                }
            }

            base.Dispose(disposing);
        }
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
