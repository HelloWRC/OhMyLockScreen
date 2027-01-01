using System.ComponentModel;
using FluentIcons.Common;
using OhMyLockScreen.Abstractions.Services.Http;
using OhMyLockScreen.Abstractions.Services.Update;
using OhMyLockScreen.Models;
using OhMyLockScreen.Models.Http;
using OhMyLockScreen.Models.Update;
using OhMyLockScreen.Services;
using OhMyLockScreen.Core;
using OhMyLockScreen.Core.Abstractions.Services.Rpc;
using OhMyLockScreen.Shared.Abstractions.Controls;
using OhMyLockScreen.Shared.Attributes;
using OhMyLockScreen.Shared.Controls.UI;
using OhMyLockScreen.Shared.Enums.SettingsPages;
using OhMyLockScreen.Shared.Helpers.UI;
using OhMyLockScreen.Services.Mcp;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace OhMyLockScreen.Views.SettingsPages;

[SettingsPageInfo("general", "通用", Icon.Settings, SettingsPageCategory.Internal)]
public sealed partial class GeneralSettingsPage : SettingsPageBase
{
    private const string McpDisabledEndpointText = "未启用 MCP";
    private const string DefaultUpdateSectionDescription = "通过 Microsoft Store 自动检测、下载并安装应用更新。";
    private const string AutoUpdateDisabledDescription =
        "当前系统不允许软件自动更新（可能已在 Microsoft Store 关闭“应用更新”或正使用按流量计费网络）。点击右侧按钮可前往 Microsoft Store 手动检查更新。";

    public static readonly DependencyProperty HasMcpErrorProperty = DependencyProperty.Register(
        nameof(HasMcpError),
        typeof(bool),
        typeof(GeneralSettingsPage),
        new PropertyMetadata(false));

    public static readonly DependencyProperty McpErrorMessageProperty = DependencyProperty.Register(
        nameof(McpErrorMessage),
        typeof(string),
        typeof(GeneralSettingsPage),
        new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty McpEndpointDisplayTextProperty = DependencyProperty.Register(
        nameof(McpEndpointDisplayText),
        typeof(string),
        typeof(GeneralSettingsPage),
        new PropertyMetadata(McpDisabledEndpointText));

    public static readonly DependencyProperty CanAutoUpdateProperty = DependencyProperty.Register(
        nameof(CanAutoUpdate),
        typeof(bool),
        typeof(GeneralSettingsPage),
        new PropertyMetadata(false));

    public static readonly DependencyProperty CanAutoDownloadUpdatesProperty = DependencyProperty.Register(
        nameof(CanAutoDownloadUpdates),
        typeof(bool),
        typeof(GeneralSettingsPage),
        new PropertyMetadata(false));

    public static readonly DependencyProperty CanInvokeUpdateActionProperty = DependencyProperty.Register(
        nameof(CanInvokeUpdateAction),
        typeof(bool),
        typeof(GeneralSettingsPage),
        new PropertyMetadata(false));

    public static readonly DependencyProperty IsUpdateBusyProperty = DependencyProperty.Register(
        nameof(IsUpdateBusy),
        typeof(bool),
        typeof(GeneralSettingsPage),
        new PropertyMetadata(false));

    public static readonly DependencyProperty UpdateActionButtonTextProperty = DependencyProperty.Register(
        nameof(UpdateActionButtonText),
        typeof(string),
        typeof(GeneralSettingsPage),
        new PropertyMetadata("检查更新"));

    public static readonly DependencyProperty UpdateSectionDescriptionProperty = DependencyProperty.Register(
        nameof(UpdateSectionDescription),
        typeof(string),
        typeof(GeneralSettingsPage),
        new PropertyMetadata(DefaultUpdateSectionDescription));

    public static readonly DependencyProperty HasUpdateErrorProperty = DependencyProperty.Register(
        nameof(HasUpdateError),
        typeof(bool),
        typeof(GeneralSettingsPage),
        new PropertyMetadata(false));

    public static readonly DependencyProperty UpdateErrorMessageProperty = DependencyProperty.Register(
        nameof(UpdateErrorMessage),
        typeof(string),
        typeof(GeneralSettingsPage),
        new PropertyMetadata(string.Empty));

    private readonly ILocalHttpServer? _httpServer;
    private readonly IAppUpdateService? _updateService;
    private Window? _window;
    private bool _isConfirmingMcpEnable;
    private bool _isHandlingUpdateAction;

    public Settings Settings { get; }

    private bool CanSetVideoIdleTimeout(VideoIdlePauseMode mode) => mode != VideoIdlePauseMode.Never;

    private void OnVideoIdleTimeoutChanged(
        Microsoft.UI.Xaml.Controls.NumberBox sender,
        Microsoft.UI.Xaml.Controls.NumberBoxValueChangedEventArgs args)
    {
        if (double.IsFinite(args.NewValue))
        {
            Settings.VideoIdleTimeoutMinutes = (int)Math.Round(args.NewValue, MidpointRounding.AwayFromZero);
        }

        sender.Value = Settings.VideoIdleTimeoutMinutes;
    }

    public string McpEndpointUrl => (_httpServer?.BaseUrl ?? LocalHttpOptions.DefaultBaseUrl) + McpServiceCollectionExtensions.McpPath;

    public string McpEndpointDisplayText
    {
        get => (string)(GetValue(McpEndpointDisplayTextProperty) ?? McpDisabledEndpointText);
        private set => SetValue(McpEndpointDisplayTextProperty, value);
    }

    public string McpServiceDescription =>
        "开启后，将在桌面模式启动本地 MCP 服务，允许 Agent 工具连接并调用场景编辑器相关功能。";

    public bool HasMcpError
    {
        get => (bool)(GetValue(HasMcpErrorProperty) ?? false);
        private set => SetValue(HasMcpErrorProperty, value);
    }

    public string McpErrorMessage
    {
        get => (string)(GetValue(McpErrorMessageProperty) ?? string.Empty);
        private set => SetValue(McpErrorMessageProperty, value);
    }

    public bool CanAutoUpdate
    {
        get => (bool)(GetValue(CanAutoUpdateProperty) ?? false);
        private set => SetValue(CanAutoUpdateProperty, value);
    }

    public bool CanAutoDownloadUpdates
    {
        get => (bool)(GetValue(CanAutoDownloadUpdatesProperty) ?? false);
        private set => SetValue(CanAutoDownloadUpdatesProperty, value);
    }

    public bool CanInvokeUpdateAction
    {
        get => (bool)(GetValue(CanInvokeUpdateActionProperty) ?? false);
        private set => SetValue(CanInvokeUpdateActionProperty, value);
    }

    public bool IsUpdateBusy
    {
        get => (bool)(GetValue(IsUpdateBusyProperty) ?? false);
        private set => SetValue(IsUpdateBusyProperty, value);
    }

    public string UpdateActionButtonText
    {
        get => (string)(GetValue(UpdateActionButtonTextProperty) ?? "检查更新");
        private set => SetValue(UpdateActionButtonTextProperty, value);
    }

    public string UpdateSectionDescription
    {
        get => (string)(GetValue(UpdateSectionDescriptionProperty) ?? DefaultUpdateSectionDescription);
        private set => SetValue(UpdateSectionDescriptionProperty, value);
    }

    public bool HasUpdateError
    {
        get => (bool)(GetValue(HasUpdateErrorProperty) ?? false);
        private set => SetValue(HasUpdateErrorProperty, value);
    }

    public string UpdateErrorMessage
    {
        get => (string)(GetValue(UpdateErrorMessageProperty) ?? string.Empty);
        private set => SetValue(UpdateErrorMessageProperty, value);
    }

    public GeneralSettingsPage()
    {
        Settings = IAppHost.GetRequiredService<SettingsService>().Settings;
        _httpServer = IAppHost.TryGetService<ILocalHttpServer>();
        _updateService = IAppHost.TryGetService<IAppUpdateService>();
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        UpdateMcpState();
        UpdateAppUpdateState();
    }

    private void OnRestartOobeClick(object sender, RoutedEventArgs args)
    {
        if (Window.Current.Content is WindowToastHost { Frame.Content: ApplicationSettingsPage } host)
        {
            DesktopNavigation.RestartOobe(host.Frame, Settings);
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        Settings.PropertyChanged -= OnSettingsPropertyChanged;
        Settings.PropertyChanged += OnSettingsPropertyChanged;

        _window = Window.Current;
        if (_window is not null)
        {
            _window.Activated -= OnWindowActivated;
            _window.Activated += OnWindowActivated;
            _window.Closed -= OnWindowClosed;
            _window.Closed += OnWindowClosed;
        }

        if (_httpServer is not null)
        {
            _httpServer.StateChanged -= OnMcpStateChanged;
            _httpServer.StateChanged += OnMcpStateChanged;
        }

        if (_updateService is not null)
        {
            _updateService.StateChanged -= OnUpdateStateChanged;
            _updateService.StateChanged += OnUpdateStateChanged;
            _ = RefreshUpdateCapabilityAsync();
        }

        UpdateMcpState();
        UpdateAppUpdateState();
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        if (IsLoaded)
        {
            return;
        }

        DetachView();
    }

    private void OnWindowClosed(object sender, CoreWindowEventArgs args) => DetachView();

    private void DetachView()
    {
        Bindings.StopTracking();
        Settings.PropertyChanged -= OnSettingsPropertyChanged;

        if (_window is not null)
        {
            _window.Activated -= OnWindowActivated;
            _window.Closed -= OnWindowClosed;
            _window = null;
        }

        if (_isConfirmingMcpEnable)
        {
            EnableMcpDialog.Hide();
        }

        if (_httpServer is not null)
        {
            _httpServer.StateChanged -= OnMcpStateChanged;
        }

        if (_updateService is not null)
        {
            _updateService.StateChanged -= OnUpdateStateChanged;
        }
    }

    private async void OnMcpEnableToggled(object sender, RoutedEventArgs args)
    {
        await HandleMcpEnableToggledAsync();
    }

    internal async Task HandleMcpEnableToggledAsync()
    {
        if (_isConfirmingMcpEnable || McpEnableToggleSwitch.IsOn == Settings.EnableMcpServer)
        {
            return;
        }

        if (!McpEnableToggleSwitch.IsOn)
        {
            Settings.EnableMcpServer = false;
            return;
        }

        if (!IsLoaded)
        {
            McpEnableToggleSwitch.IsOn = Settings.EnableMcpServer;
            return;
        }

        _isConfirmingMcpEnable = true;
        try
        {
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362))
            {
                EnableMcpDialog.XamlRoot = PageRoot.XamlRoot;
            }

            var result = await EnableMcpDialog.ShowAsync();
            if (result == ContentDialogResult.Primary && IsLoaded)
            {
                Settings.EnableMcpServer = true;
            }

            McpEnableToggleSwitch.IsOn = Settings.EnableMcpServer;
        }
        catch (Exception exception)
        {
            McpEnableToggleSwitch.IsOn = Settings.EnableMcpServer;
            if (IsLoaded)
            {
                this.ShowErrorToast("无法显示确认窗口", exception);
            }
        }
        finally
        {
            _isConfirmingMcpEnable = false;
        }
    }

    private async void OnInstallScreenSaverClick(object sender, RoutedEventArgs args)
    {
        var dispatcher = Dispatcher;
        var button = (Button)sender;
        button.IsEnabled = false;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var error = await IAppHost.GetRequiredService<IDesktopHostRpc>().InstallScreenSaverAsync(timeout.Token);
            if (error != null) DispatchIfLoaded(() => this.ShowErrorToast(error));
        }
        catch (Exception error)
        {
            DispatchIfLoaded(() => this.ShowErrorToast("无法设置屏幕保护程序", error));
        }
        finally
        {
            await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => button.IsEnabled = true);
        }
    }

    private async void OnCopyMcpEndpointClick(object sender, RoutedEventArgs args) =>
        await CopyMcpEndpointAsync();

    internal async Task CopyMcpEndpointAsync()
    {
        if (!Settings.EnableMcpServer)
        {
            return;
        }

        try
        {
            await ClipboardHelper.CopyTextAsync(Dispatcher, McpEndpointUrl);
        }
        catch (Exception exception)
        {
            DispatchIfLoaded(() => this.ShowErrorToast("复制 MCP 端点地址失败", exception));
            return;
        }

        DispatchIfLoaded(() => this.ShowSuccessToast("已复制 MCP 端点地址"));
    }

    private async void OnUpdateActionClick(object sender, RoutedEventArgs args) =>
        await HandleUpdateActionClickAsync();

    internal async Task HandleUpdateActionClickAsync()
    {
        if (_updateService is null || _isHandlingUpdateAction)
        {
            return;
        }

        _isHandlingUpdateAction = true;
        if (IsLoaded)
        {
            UpdateAppUpdateState();
        }

        try
        {
            var canAutoUpdate = await _updateService.RefreshSystemCapabilityAsync();
            DispatchUpdateAppUpdateState();

            if (!canAutoUpdate)
            {
                await _updateService.OpenStorePageAsync();
                return;
            }

            var current = _updateService.CurrentState;
            switch (current.Status)
            {
                case AppUpdateStatus.UpdateAvailable:
                    await _updateService.DownloadAvailableUpdatesAsync();
                    break;

                case AppUpdateStatus.ReadyToInstall:
                    await _updateService.DeployDownloadedUpdatesAsync();
                    break;

                case AppUpdateStatus.Failed when current.CanRetryDeploy:
                    await _updateService.DeployDownloadedUpdatesAsync();
                    break;

                case AppUpdateStatus.Failed when current.CanRetryDownload:
                    await _updateService.DownloadAvailableUpdatesAsync();
                    break;

                case AppUpdateStatus.Idle:
                case AppUpdateStatus.UpToDate:
                case AppUpdateStatus.Failed:
                    await _updateService.CheckForUpdatesAsync(isManual: true);
                    break;
            }
        }
        finally
        {
            _isHandlingUpdateAction = false;
            DispatchUpdateAppUpdateState();
        }
    }

    private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        var isReset = string.IsNullOrEmpty(args.PropertyName);
        if (isReset || string.Equals(args.PropertyName, nameof(Settings.EnableMcpServer), StringComparison.Ordinal))
        {
            DispatchUpdateMcpState();
        }

        if (isReset || string.Equals(args.PropertyName, nameof(Settings.AutoCheckUpdates), StringComparison.Ordinal))
        {
            DispatchUpdateAppUpdateState();
        }
    }

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == CoreWindowActivationState.Deactivated || !IsLoaded)
        {
            return;
        }

        _ = RefreshUpdateCapabilityAsync();
    }

    private async Task RefreshUpdateCapabilityAsync()
    {
        if (_updateService is null)
        {
            return;
        }

        await _updateService.RefreshSystemCapabilityAsync();
        DispatchUpdateAppUpdateState();
    }

    private void OnMcpStateChanged(object? sender, EventArgs args) => DispatchUpdateMcpState();

    private void OnUpdateStateChanged(object? sender, AppUpdateSnapshot args) => DispatchUpdateAppUpdateState();

    private void DispatchUpdateMcpState() => DispatchIfLoaded(UpdateMcpState);

    private void DispatchUpdateAppUpdateState() => DispatchIfLoaded(UpdateAppUpdateState);

    private void DispatchIfLoaded(Action update)
    {
        if (Dispatcher.HasThreadAccess)
        {
            if (IsLoaded)
            {
                update();
            }

            return;
        }

        _ = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
        {
            if (IsLoaded)
            {
                update();
            }
        });
    }

    private void UpdateMcpState()
    {
        McpEndpointDisplayText = Settings.EnableMcpServer ? McpEndpointUrl : McpDisabledEndpointText;
        var hasError = Settings.EnableMcpServer && _httpServer is { State: LocalHttpServerState.Failed } &&
                       !string.IsNullOrWhiteSpace(_httpServer.LastError);
        HasMcpError = hasError;
        McpErrorMessage = hasError ? _httpServer!.LastError! : string.Empty;
    }

    private void UpdateAppUpdateState()
    {
        if (_updateService is null)
        {
            CanAutoUpdate = false;
            CanAutoDownloadUpdates = false;
            IsUpdateBusy = false;
            CanInvokeUpdateAction = false;
            UpdateActionButtonText = "前往商店检查更新";
            UpdateSectionDescription = AutoUpdateDisabledDescription;
            HasUpdateError = false;
            UpdateErrorMessage = string.Empty;
            return;
        }

        var snapshot = _updateService.CurrentState;
        if (!snapshot.IsCapabilityKnown)
        {
            CanAutoUpdate = false;
            CanAutoDownloadUpdates = false;
            IsUpdateBusy = true;
            CanInvokeUpdateAction = false;
            UpdateActionButtonText = "正在获取状态…";
            UpdateSectionDescription = "正在获取系统更新状态…";
            HasUpdateError = false;
            UpdateErrorMessage = string.Empty;
            return;
        }

        if (!snapshot.CanAutoUpdate)
        {
            CanAutoUpdate = false;
            CanAutoDownloadUpdates = false;
            IsUpdateBusy = _isHandlingUpdateAction;
            CanInvokeUpdateAction = !_isHandlingUpdateAction;
            UpdateActionButtonText = "前往商店检查更新";
            UpdateSectionDescription = AutoUpdateDisabledDescription;
            HasUpdateError = false;
            UpdateErrorMessage = string.Empty;
            return;
        }

        CanAutoUpdate = true;
        CanAutoDownloadUpdates = Settings.AutoCheckUpdates;

        switch (snapshot.Status)
        {
            case AppUpdateStatus.Checking:
                IsUpdateBusy = true;
                CanInvokeUpdateAction = false;
                UpdateActionButtonText = "正在检查…";
                UpdateSectionDescription = "正在向 Microsoft Store 检查更新…";
                HasUpdateError = false;
                UpdateErrorMessage = string.Empty;
                break;

            case AppUpdateStatus.UpToDate:
                IsUpdateBusy = false;
                CanInvokeUpdateAction = true;
                UpdateActionButtonText = "检查更新";
                UpdateSectionDescription = "当前已是最新版本。";
                HasUpdateError = false;
                UpdateErrorMessage = string.Empty;
                break;

            case AppUpdateStatus.UpdateAvailable:
                IsUpdateBusy = false;
                CanInvokeUpdateAction = true;
                UpdateActionButtonText = "下载更新";
                UpdateSectionDescription = "检测到可用的应用更新。";
                HasUpdateError = false;
                UpdateErrorMessage = string.Empty;
                break;

            case AppUpdateStatus.Downloading:
                var percent = (int)Math.Clamp(
                    Math.Round((double.IsFinite(snapshot.DownloadProgress) ? snapshot.DownloadProgress : 0d) * 100d,
                        MidpointRounding.AwayFromZero),
                    0,
                    100);
                IsUpdateBusy = true;
                CanInvokeUpdateAction = false;
                UpdateActionButtonText = snapshot.IsProgressIndeterminate ? "正在下载…" : $"正在下载 {percent}%";
                UpdateSectionDescription = snapshot.IsMandatory ? "正在下载强制更新…" : "正在后台下载应用更新…";
                HasUpdateError = false;
                UpdateErrorMessage = string.Empty;
                break;

            case AppUpdateStatus.ReadyToInstall:
                IsUpdateBusy = false;
                CanInvokeUpdateAction = true;
                UpdateActionButtonText = "重启并安装更新";
                UpdateSectionDescription = "更新已下载完成，可点击立即重启并安装，或在关闭编辑器后自动部署。";
                HasUpdateError = false;
                UpdateErrorMessage = string.Empty;
                break;

            case AppUpdateStatus.Deploying:
                IsUpdateBusy = true;
                CanInvokeUpdateAction = false;
                UpdateActionButtonText = "正在部署…";
                UpdateSectionDescription = "正在请求系统部署更新，应用将自动关闭…";
                HasUpdateError = false;
                UpdateErrorMessage = string.Empty;
                break;

            case AppUpdateStatus.Failed:
                IsUpdateBusy = false;
                CanInvokeUpdateAction = true;
                UpdateActionButtonText = snapshot.CanRetryDeploy
                    ? "重试部署"
                    : snapshot.CanRetryDownload
                        ? "重试下载"
                        : "检查更新";
                UpdateSectionDescription = DefaultUpdateSectionDescription;
                HasUpdateError = !string.IsNullOrWhiteSpace(snapshot.LastError);
                UpdateErrorMessage = snapshot.LastError ?? string.Empty;
                break;

            default:
                IsUpdateBusy = false;
                CanInvokeUpdateAction = true;
                UpdateActionButtonText = "检查更新";
                UpdateSectionDescription = DefaultUpdateSectionDescription;
                HasUpdateError = false;
                UpdateErrorMessage = string.Empty;
                break;
        }

        if (_isHandlingUpdateAction && !IsUpdateBusy)
        {
            IsUpdateBusy = true;
            CanInvokeUpdateAction = false;
        }
    }
}
