using FluentIcons.Common;
using OhMyLockScreen.Abstractions.Services.Mcp;
using OhMyLockScreen.Models;
using OhMyLockScreen.Models.Mcp;
using OhMyLockScreen.Services;
using OhMyLockScreen.Shared;
using OhMyLockScreen.Shared.Abstractions.Controls;
using OhMyLockScreen.Shared.Attributes;
using OhMyLockScreen.Shared.Enums.SettingsPages;
using OhMyLockScreen.Shared.Models.Mcp;
using Windows.UI.Core;
using Windows.UI.Xaml;

namespace OhMyLockScreen.Views.SettingsPages;

[SettingsPageInfo("general", "通用", Icon.Settings, SettingsPageCategory.Internal)]
public sealed partial class GeneralSettingsPage : SettingsPageBase
{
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

    private readonly IMcpServerService? _mcpServer;

    public Settings Settings { get; }

    public string McpServiceDescription =>
        $"开启后，将在桌面模式监听 {_mcpServer?.EndpointUrl ?? McpHttpQueueProtocol.DefaultEndpointUrl}，允许 Agent 工具连接并调用场景编辑器相关功能。";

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
        if (_mcpServer is null)
        {
            return;
        }

        _mcpServer.StateChanged -= OnMcpStateChanged;
        _mcpServer.StateChanged += OnMcpStateChanged;
        UpdateMcpState();
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        if (IsLoaded || _mcpServer is null)
        {
            return;
        }

        _mcpServer.StateChanged -= OnMcpStateChanged;
    }

    private void OnMcpStateChanged(object? sender, EventArgs args)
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
        var hasError = _mcpServer is { State: McpServerState.Failed } &&
                       !string.IsNullOrWhiteSpace(_mcpServer.LastError);
        HasMcpError = hasError;
        McpErrorMessage = hasError ? _mcpServer!.LastError! : string.Empty;
    }
}
