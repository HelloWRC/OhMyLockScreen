using FluentIcons.Common;
using OhMyLockScreen.Core;
using OhMyLockScreen.Shared.Abstractions.Controls;
using OhMyLockScreen.Shared.Attributes;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace Microsoft.UI.Xaml.Controls
{
    public sealed class NumberBox
    {
        public double Value { get; set; }
    }

    public sealed class NumberBoxValueChangedEventArgs(double newValue) : EventArgs
    {
        public double NewValue => newValue;
    }
}

namespace Windows.ApplicationModel.DataTransfer
{
    public sealed class DataPackage
    {
        public string? Text { get; private set; }

        public void SetText(string value) => Text = value;
    }

    public static class Clipboard
    {
        public static string? LastText { get; private set; }
        public static int SetContentCalls { get; private set; }
        public static int FlushCalls { get; private set; }
        public static Exception? NextError { get; set; }
        public static Func<int, Exception?>? SetContentErrorProvider { get; set; }
        public static Func<int, Exception?>? FlushErrorProvider { get; set; }

        public static void SetContent(DataPackage content)
        {
            var attempt = ++SetContentCalls;
            var error = SetContentErrorProvider?.Invoke(attempt) ?? NextError;
            if (error is not null)
            {
                throw error;
            }

            LastText = content.Text;
        }

        public static void Flush()
        {
            var attempt = ++FlushCalls;
            var error = FlushErrorProvider?.Invoke(attempt) ?? NextError;
            if (error is not null)
            {
                throw error;
            }
        }

        internal static void Reset()
        {
            LastText = null;
            SetContentCalls = 0;
            FlushCalls = 0;
            NextError = null;
            SetContentErrorProvider = null;
            FlushErrorProvider = null;
        }
    }
}

namespace Windows.UI.Xaml.Controls
{
    public enum ContentDialogResult
    {
        None,
        Primary,
        Secondary
    }

    public sealed class ContentDialogButtonClickEventArgs
    {
        public bool Cancel { get; set; }
    }

    public sealed class ContentDialog : FrameworkElement
    {
        private TaskCompletionSource<ContentDialogResult>? _pendingShow;

        public int ShowCalls { get; private set; }
        public int HideCalls { get; private set; }
        public bool DeferShow { get; set; }
        public ContentDialogResult NextResult { get; set; } = ContentDialogResult.None;
        public Func<Task<ContentDialogResult>>? ShowHandler { get; set; }

        public Task<ContentDialogResult> ShowAsync()
        {
            ShowCalls++;
            if (ShowHandler is not null)
            {
                return ShowHandler();
            }

            if (DeferShow)
            {
                var tcs = new TaskCompletionSource<ContentDialogResult>();
                _pendingShow = tcs;
                return tcs.Task;
            }

            return Task.FromResult(NextResult);
        }

        public void Complete(ContentDialogResult result)
        {
            var pending = Interlocked.Exchange(ref _pendingShow, null);
            pending?.TrySetResult(result);
        }

        public void Hide()
        {
            HideCalls++;
            var pending = Interlocked.Exchange(ref _pendingShow, null);
            pending?.TrySetResult(ContentDialogResult.None);
        }
    }

    public sealed class ToggleSwitch : FrameworkElement
    {
        private bool _isOn;
        public bool IsEnabled { get; set; } = true;

        public bool IsOn
        {
            get => _isOn;
            set
            {
                if (_isOn == value)
                {
                    return;
                }

                _isOn = value;
                Toggled?.Invoke(this, new RoutedEventArgs());
            }
        }

        public event UwpEventHandler<RoutedEventArgs>? Toggled;
    }

    public sealed class TextBox : FrameworkElement
    {
        public string Text { get; set; } = string.Empty;
    }
}

namespace OhMyLockScreen.Controls.Settings
{
    public sealed partial class LockScreenProviderControl
    {
        private new Shared.Controls.Scene.TestCompiledBindings Bindings { get; } = new(() => { });
        internal ProviderSettingsCard ProviderCard { get; } = new();
        internal ProviderSettingsCard LegacySetupCard { get; } = new();
        internal Button SwitcherLink { get; } = new() { Visibility = Visibility.Collapsed };
        internal ToggleSwitch ProviderToggle { get; } = new() { IsEnabled = false, Visibility = Visibility.Collapsed };
        internal StackPanel SetupActions { get; } = new();
        internal Button EnableButton { get; } = new() { IsEnabled = false };
        internal Button RetryButton { get; } = new() { Visibility = Visibility.Collapsed };
        internal Button NotNowButton { get; } = new();
        internal ContentDialog RestartExplorerDialog { get; } = new();
        internal WarningBar EnvironmentWarning { get; } = new();

        internal sealed class ProviderSettingsCard : Grid
        {
            public bool IsExpanded { get; set; }
            public string Description { get; set; } = "";
        }

        internal sealed class WarningBar
        {
            public bool IsOpen { get; set; }
            public string Message { get; set; } = "";
        }

        private void InitializeComponent()
        {
            ProviderToggle.Toggled += OnProviderToggled;
            EnableButton.Click += OnEnableClick;
            RetryButton.Click += OnRetryClick;
            NotNowButton.Click += OnNotNowClick;
        }
    }

    public sealed class ThirdPartyLibrariesDrawer : FrameworkElement
    {
        public IReadOnlyList<OhMyLockScreen.Models.NuGetLicenseInfo> Libraries { get; private set; } = [];

        public void SetLibraries(IReadOnlyList<OhMyLockScreen.Models.NuGetLicenseInfo> libraries) =>
            Libraries = libraries;
    }
}

namespace OhMyLockScreen.Views
{
    public sealed class ApplicationSettingsPage : Page;
    public sealed class OobePage : Page;
    public sealed class EasterPage : Page;
    public sealed partial class SceneManagerPage : Page
    {
        private Shared.Abstractions.Services.Scene.ISceneService _scenes =>
            IAppHost.GetRequiredService<Shared.Abstractions.Services.Scene.ISceneService>();

        public int WallpaperRequests { get; private set; }
        public int ShowcaseRequests { get; private set; }

        public void FinishImportQueue() => RunPendingOobeAction();

        private void OpenWallpaperEngineDrawer() => WallpaperRequests++;

        private Task OpenShowcaseAsync()
        {
            ShowcaseRequests++;
            return Task.CompletedTask;
        }
    }
}

namespace OhMyLockScreen.Views.SettingsPages
{
    public sealed partial class GeneralSettingsPage
    {
        private new Shared.Controls.Scene.TestCompiledBindings Bindings { get; } = new(() => { });
        internal Grid PageRoot { get; } = new();
        internal ContentDialog EnableMcpDialog { get; } = new();
        internal ToggleSwitch McpEnableToggleSwitch { get; } = new();

        private void InitializeComponent()
        {
            McpEnableToggleSwitch.Toggled += OnMcpEnableToggled;
            McpEnableToggleSwitch.IsOn = Settings.EnableMcpServer;
            Settings.PropertyChanged += (_, args) =>
            {
                if (string.IsNullOrEmpty(args.PropertyName) ||
                    string.Equals(args.PropertyName, nameof(OhMyLockScreen.Models.Settings.EnableMcpServer), StringComparison.Ordinal))
                {
                    McpEnableToggleSwitch.IsOn = Settings.EnableMcpServer;
                }
            };
        }

        public void ClickCopyMcpEndpoint() => OnCopyMcpEndpointClick(this, new());

        public void ClickRestartOobe() => OnRestartOobeClick(this, new());

        public Task ClickUpdateActionAsync() => HandleUpdateActionClickAsync();
    }

    public sealed partial class AboutSettingsPage
    {
        internal Grid PageRoot { get; } = new();
        internal ContentDialog DiagnosticInfoDialog { get; } = new();
        internal ContentDialog EnableDebugDialog { get; } = new();
        internal TextBox DebugConfirmTextBox { get; } = new();

        private void InitializeComponent() { }

        public void TapCopyright(Windows.UI.Xaml.DependencyObject card, Windows.UI.Xaml.DependencyObject source) =>
            OnCopyrightTapped(card, new() { OriginalSource = source });

        public Task TapDebugEntryAsync(bool requireConfirmation) =>
            HandleDebugEntryTapAsync(requireConfirmation);

        public void TapDebugWarningText() =>
            OnDebugWarningTextTapped(this, new());

        public Task ClickContributorsAsync() => LaunchContributorsAsync();

        public Task ClickReportBugAsync() => LaunchBugReportAsync();

        public Task ClickFeatureRequestAsync() => LaunchFeatureRequestAsync();

        public Task ClickOtherIssuesAsync() => LaunchOtherIssuesAsync();

        public Task ClickViewDiagnosticInfoAsync() => ShowDiagnosticInfoAsync();

        public void ClickCopyDiagnosticInfo() => CopyDiagnosticInfoAsync().GetAwaiter().GetResult();

        public Task ClickCopyDiagnosticInfoAsync() => CopyDiagnosticInfoAsync();

        public void ClickThirdPartyLibs() => OnThirdPartyLibsClick(this, new());
    }

    public sealed partial class DebugSettingsPage
    {
        internal Border LayoutCycleTarget { get; } = new() { Width = 10 };

        private void InitializeComponent() { }

        internal void ClickLayoutCycle() => OnLayoutCycleClick(this, new());
    }

    public sealed partial class SystemStatusIconsSettingsPage
    {
        private void InitializeComponent() { }
    }

    [SettingsPageInfo("wide-title", "Wide title", Icon.Settings)]
    [FullWidthPage]
    public sealed class WideTitleSettingsPage : SettingsPageBase;

    [SettingsPageInfo("hidden-title", "Hidden title", Icon.Settings)]
    [HidePageTitle]
    public sealed class HiddenTitleSettingsPage : SettingsPageBase;
}
