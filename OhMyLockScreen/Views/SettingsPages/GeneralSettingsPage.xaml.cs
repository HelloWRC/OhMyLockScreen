using System.ComponentModel;
using FluentIcons.Common;
using OhMyLockScreen.Abstractions.Services.Mcp;
using OhMyLockScreen.Models;
using OhMyLockScreen.Models.Mcp;
using OhMyLockScreen.Services;
using OhMyLockScreen.Shared;
using OhMyLockScreen.Shared.Abstractions.Controls;
using OhMyLockScreen.Shared.Attributes;
using OhMyLockScreen.Shared.Enums.SettingsPages;
using OhMyLockScreen.Shared.Helpers.UI;
using OhMyLockScreen.Shared.Models.Mcp;
using Windows.ApplicationModel.DataTransfer;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace OhMyLockScreen.Views.SettingsPages;

[SettingsPageInfo("general", "通用", Icon.Settings, SettingsPageCategory.Internal)]
public sealed partial class GeneralSettingsPage : SettingsPageBase
{
    private const string McpDisabledEndpointText = "未启用 MCP";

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

    private readonly IMcpServerService? _mcpServer;
    private bool _isConfirmingMcpEnable;

    public Settings Settings { get; }

    public string McpEndpointUrl => _mcpServer?.EndpointUrl ?? McpHttpQueueProtocol.DefaultEndpointUrl;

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

    public GeneralSettingsPage()
    {
        Settings = IAppHost.GetRequiredService<SettingsService>().Settings;
        _mcpServer = IAppHost.TryGetService<IMcpServerService>();
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        UpdateMcpState();
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        Settings.PropertyChanged -= OnSettingsPropertyChanged;
        Settings.PropertyChanged += OnSettingsPropertyChanged;

        if (_mcpServer is not null)
        {
            _mcpServer.StateChanged -= OnMcpStateChanged;
            _mcpServer.StateChanged += OnMcpStateChanged;
        }

        UpdateMcpState();
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        if (IsLoaded)
        {
            return;
        }

        Settings.PropertyChanged -= OnSettingsPropertyChanged;

        if (_isConfirmingMcpEnable)
        {
            EnableMcpDialog.Hide();
        }

        if (_mcpServer is null)
        {
            return;
        }

        _mcpServer.StateChanged -= OnMcpStateChanged;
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

    private void OnCopyMcpEndpointClick(object sender, RoutedEventArgs args)
    {
        if (!Settings.EnableMcpServer)
        {
            return;
        }

        try
        {
            var package = new DataPackage();
            package.SetText(McpEndpointUrl);
            Clipboard.SetContent(package);
            Clipboard.Flush();
        }
        catch (Exception exception)
        {
            if (IsLoaded)
            {
                this.ShowErrorToast("复制 MCP 端点地址失败", exception);
            }

            return;
        }

        if (IsLoaded)
        {
            this.ShowSuccessToast("已复制 MCP 端点地址");
        }
    }

    private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (!string.IsNullOrEmpty(args.PropertyName) &&
            !string.Equals(args.PropertyName, nameof(Settings.EnableMcpServer), StringComparison.Ordinal))
        {
            return;
        }

        DispatchUpdateMcpState();
    }

    private void OnMcpStateChanged(object? sender, EventArgs args) => DispatchUpdateMcpState();

    private void DispatchUpdateMcpState()
    {
        if (Dispatcher.HasThreadAccess)
        {
            if (IsLoaded)
            {
                UpdateMcpState();
            }

            return;
        }

        _ = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
        {
            if (IsLoaded)
            {
                UpdateMcpState();
            }
        });
    }

    private void UpdateMcpState()
    {
        McpEndpointDisplayText = Settings.EnableMcpServer ? McpEndpointUrl : McpDisabledEndpointText;
        var hasError = _mcpServer is { State: McpServerState.Failed } &&
                       !string.IsNullOrWhiteSpace(_mcpServer.LastError);
        HasMcpError = hasError;
        McpErrorMessage = hasError ? _mcpServer!.LastError! : string.Empty;
    }
}
