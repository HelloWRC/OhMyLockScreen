using OhMyLockScreen.Services.LockScreenProvider;
using OhMyLockScreen.Core;
using OhMyLockScreen.Shared.Helpers.UI;
using OhMyLockScreen.Core.Models.LockScreenProvider;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace OhMyLockScreen.Controls.Settings;

public sealed partial class LockScreenProviderControl : UserControl
{
    private const string SwitcherInstructions = "下载并运行 LockScreenSwitcher.exe，在“锁屏提供方”中选择 OhMyLockScreen，点击“确认”。";
    private readonly LockScreenReplacementService _service;
    private readonly bool _supportsExcludedKey;
    private Window? _window;
    private int _revision;
    private bool _providerEnabled;
    private bool _changing;
    private bool _setupActive;

    public Models.Settings? Settings { get; set; }
    public bool IsSetup { get; set; }
    private Thickness WarningMargin => IsSetup ? new Thickness(0, 0, 0, 6) : new Thickness(0, 6, 0, 0);
    public event EventHandler? SetupCompleted;

    public LockScreenProviderControl() : this(
        IAppHost.GetRequiredService<LockScreenReplacementService>(),
        OperatingSystem.IsWindowsVersionAtLeast(10, 0, LockScreenProviderProtocol.ExcludedKeyMinBuild))
    {
    }

    internal LockScreenProviderControl(LockScreenReplacementService service, bool supportsExcludedKey = true)
    {
        _service = service;
        _supportsExcludedKey = supportsExcludedKey;
        InitializeComponent();
        if (!supportsExcludedKey)
        {
            ProviderCard.Description = SwitcherInstructions;
            SwitcherLink.Visibility = Visibility.Visible;
            EnableButton.Visibility = Visibility.Collapsed;
        }

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        ProviderCard.Visibility = IsSetup ? Visibility.Collapsed : Visibility.Visible;
        LegacySetupCard.Visibility = IsSetup && !_supportsExcludedKey ? Visibility.Visible : Visibility.Collapsed;
        SetupActions.Visibility = IsSetup ? Visibility.Visible : Visibility.Collapsed;
        if (!IsSetup || _setupActive)
        {
            Start();
        }
    }

    internal void BeginSetup()
    {
        _setupActive = true;
        if (IsLoaded)
        {
            Start();
        }
    }

    private void Start()
    {
        if (_window != null)
        {
            return;
        }

        _window = Window.Current;
        _window.Activated += OnWindowActivated;
        _window.Closed += OnWindowClosed;
        Refresh();
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        if (!IsLoaded)
        {
            DetachView();
        }
    }

    private void OnWindowClosed(object sender, CoreWindowEventArgs args) => DetachView();

    private void DetachView()
    {
        Bindings.StopTracking();
        Stop();
    }

    private void Stop()
    {
        _revision++;
        _changing = false;
        if (_window != null)
        {
            _window.Activated -= OnWindowActivated;
            _window.Closed -= OnWindowClosed;
            _window = null;
        }
    }

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState != CoreWindowActivationState.Deactivated && !_changing)
        {
            Refresh();
        }
    }

    private void OnNotNowClick(object sender, RoutedEventArgs args) => CompleteSetup();

    private void CompleteSetup()
    {
        _setupActive = false;
        Stop();
        SetupCompleted?.Invoke(this, EventArgs.Empty);
    }

    private void OnEnableClick(object sender, RoutedEventArgs args) => Refresh(true);

    private void OnRetryClick(object sender, RoutedEventArgs args) => Refresh();

    private void OnProviderToggled(object sender, RoutedEventArgs args)
    {
        if (ProviderToggle.IsEnabled)
        {
            Refresh(ProviderToggle.IsOn);
        }
    }

    private void Refresh(bool? enable = null)
    {
        if (_window == null || _changing || (enable.HasValue && !_supportsExcludedKey))
        {
            return;
        }

        _changing = enable.HasValue;
        ProviderToggle.IsEnabled = EnableButton.IsEnabled = false;
        RetryButton.IsEnabled = false;
        NotNowButton.IsEnabled = !_changing;
        _ = ExecuteAsync(_window.Dispatcher, ++_revision, enable);
    }

    private async Task ExecuteAsync(CoreDispatcher dispatcher, int revision, bool? enable)
    {
        LockScreenProviderResponse response;
        try
        {
            response = enable.HasValue ? await _service.SetEnabledAsync(enable.Value) : await _service.QueryAsync();
        }
        catch (Exception exception)
        {
            await DispatchAsync(dispatcher, revision, () =>
            {
                _changing = false;
                if (enable.HasValue)
                {
                    this.ShowErrorToast("无法更改系统锁屏设置", exception);
                    Refresh();
                    return;
                }

                ProviderToggle.Visibility = Visibility.Collapsed;
                if (!_supportsExcludedKey)
                {
                    ProviderCard.Description = SwitcherInstructions;
                }

                EnvironmentWarning.Message = $"无法读取系统锁屏设置：{exception.Message}";
                EnvironmentWarning.IsOpen = true;
                RetryButton.Visibility = Visibility.Visible;
                RetryButton.IsEnabled = NotNowButton.IsEnabled = true;
            });
            return;
        }

        await DispatchAsync(dispatcher, revision, () =>
        {
            RetryButton.Visibility = Visibility.Collapsed;
            if (!IsSetup && _providerEnabled != response.IsEnabled)
            {
                _providerEnabled = response.IsEnabled;
                ProviderCard.IsExpanded = _providerEnabled;
            }

            if (_supportsExcludedKey)
            {
                ProviderToggle.Visibility = Visibility.Visible;
                ProviderToggle.IsOn = response.IsEnabled;
            }
            else
            {
                ProviderCard.Description = response.IsEnabled
                    ? "已启用 OhMyLockScreen。要恢复默认锁屏，请在 LockScreenSwitcher 中选择 Windows 默认锁屏并确认。"
                    : SwitcherInstructions;
            }

            EnvironmentWarning.Message = response.EnableWarning ?? string.Empty;
            EnvironmentWarning.IsOpen = response.EnableWarning != null;
            if (response.NeedsExplorerRestart)
            {
                _ = ConfirmRestartAsync(dispatcher, revision, response);
            }
            else
            {
                Finish(response);
            }
        });
    }

    private async Task ConfirmRestartAsync(CoreDispatcher dispatcher, int revision, LockScreenProviderResponse response)
    {
        Exception? failure = null;
        try
        {
            RestartExplorerDialog.XamlRoot = XamlRoot;
            var choice = await RestartExplorerDialog.ShowAsync();
            if (choice == ContentDialogResult.Primary && Volatile.Read(ref _revision) == revision)
            {
                await _service.RestartExplorerAsync();
            }
        }
        catch (Exception exception)
        {
            failure = exception;
        }

        await DispatchAsync(dispatcher, revision, () =>
        {
            if (failure != null)
            {
                this.ShowErrorToast("锁屏设置已保存，未能重启资源管理器。请稍后注销或重启系统。", failure);
            }

            Finish(response);
        });
    }

    private void Finish(LockScreenProviderResponse response)
    {
        _changing = false;
        if (IsSetup && response.IsEnabled)
        {
            CompleteSetup();
            return;
        }

        ProviderToggle.IsEnabled = _supportsExcludedKey && (response.IsEnabled || response.EnableWarning == null);
        EnableButton.IsEnabled = _supportsExcludedKey && response.EnableWarning == null;
        NotNowButton.IsEnabled = true;
    }

    private async Task DispatchAsync(CoreDispatcher dispatcher, int revision, Action update)
    {
        void Apply()
        {
            if (revision == _revision && _window != null && IsLoaded)
            {
                update();
            }
        }

        if (dispatcher.HasThreadAccess)
        {
            Apply();
        }
        else
        {
            await dispatcher.TryRunAsync(CoreDispatcherPriority.Normal, () => Apply());
        }
    }
}
