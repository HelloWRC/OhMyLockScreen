using FluentIcons.Common;
using OhMyLockScreen.Controls.Settings;
using OhMyLockScreen.Helpers;
using OhMyLockScreen.Models;
using OhMyLockScreen.Services;
using OhMyLockScreen.Shared;
using OhMyLockScreen.Shared.Abstractions.Controls;
using OhMyLockScreen.Shared.Attributes;
using OhMyLockScreen.Shared.Controls.UI;
using OhMyLockScreen.Shared.Enums.SettingsPages;
using OhMyLockScreen.Shared.Helpers.UI;
using Windows.System;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Media;

namespace OhMyLockScreen.Views.SettingsPages;

[SettingsPageInfo("about", "关于", Icon.Info, SettingsPageCategory.About)]
public sealed partial class AboutSettingsPage : SettingsPageBase
{
    public static readonly DependencyProperty DiagnosticInfoTextProperty = DependencyProperty.Register(
        nameof(DiagnosticInfoText),
        typeof(string),
        typeof(AboutSettingsPage),
        new PropertyMetadata(string.Empty));

    private const string DebugConfirmPhrase =
        "我已知晓并同意，开发者不对以非开发用途使用此页面功能造成的任何后果负责，也不接受以非开发用途使用此页面功能产生的 Bug 的反馈";
    private static readonly Uri ContributorsUri = new("https://github.com/HelloWRC/OhMyLockScreen/graphs/contributors");
    private int _copyrightTapCount;
    private int _debugEntryTapCount;
    private int _debugWarningTapCount;
    private IReadOnlyList<NuGetLicenseInfo>? _thirdPartyLibs;
    private bool _isShowingDiagnosticDialog;
    private bool _isConfirmingDebugEnable;

    public string DisplayVersion => App.AppVersionLong;

    public string DiagnosticInfoText
    {
        get => (string)(GetValue(DiagnosticInfoTextProperty) ?? string.Empty);
        private set => SetValue(DiagnosticInfoTextProperty, value);
    }

    public AboutSettingsPage()
    {
        InitializeComponent();
        Unloaded += OnUnloaded;
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        if (IsLoaded)
        {
            return;
        }

        if (_isShowingDiagnosticDialog)
        {
            DiagnosticInfoDialog.Hide();
        }

        if (_isConfirmingDebugEnable)
        {
            EnableDebugDialog.Hide();
        }
    }

    private async void OnDebugEntryTapped(object sender, RoutedEventArgs args)
    {
#if DEBUG
        const bool requireConfirmation = false;
#else
        const bool requireConfirmation = true;
#endif
        await HandleDebugEntryTapAsync(requireConfirmation);
    }

    private void OnDebugWarningTextTapped(object sender, RoutedEventArgs args)
    {
        _debugWarningTapCount++;
    }

    internal async Task HandleDebugEntryTapAsync(bool requireConfirmation)
    {
        if (_isConfirmingDebugEnable)
        {
            return;
        }

        if (IAppHost.TryGetService<SettingsService>()?.Settings is not { } settings)
        {
            return;
        }

        _debugEntryTapCount++;
        if (settings.IsDebugOptionsEnabled)
        {
            DispatchToast(() => this.ShowToast("您已启用调试菜单，无需继续操作。"));
            return;
        }

        if (_debugEntryTapCount < 10)
        {
            return;
        }

        _debugEntryTapCount = 0;
        if (requireConfirmation)
        {
            _isConfirmingDebugEnable = true;
            _debugWarningTapCount = 0;
            DebugConfirmTextBox.Text = string.Empty;
            ContentDialogResult result;
            try
            {
                if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362))
                {
                    EnableDebugDialog.XamlRoot = PageRoot.XamlRoot;
                }

                result = await EnableDebugDialog.ShowAsync();
            }
            catch (Exception exception)
            {
                DispatchToast(() => this.ShowErrorToast("无法显示启用调试菜单确认窗口", exception));
                return;
            }
            finally
            {
                _isConfirmingDebugEnable = false;
            }

            if (result != ContentDialogResult.Primary)
            {
                return;
            }

            if (_debugWarningTapCount != 3 &&
                !string.Equals(DebugConfirmTextBox.Text, DebugConfirmPhrase, StringComparison.Ordinal))
            {
                DispatchToast(() => this.ShowWarningToast("验证结果不正确，请重新输入。"));
                return;
            }
        }

        settings.IsDebugOptionsEnabled = true;
        DispatchToast(() => this.ShowSuccessToast("已启用调试菜单。"));
    }

    private void OnCopyrightTapped(object sender, RoutedEventArgs args)
    {
        for (var element = args.OriginalSource as DependencyObject;
             element != null && !ReferenceEquals(element, sender);
             element = VisualTreeHelper.GetParent(element))
        {
            if (element is ButtonBase)
            {
                return;
            }
        }

        if (++_copyrightTapCount == 10)
        {
            _copyrightTapCount = 0;
            if (Window.Current.Content is WindowToastHost { Frame.Content: ApplicationSettingsPage } host)
            {
                host.Frame.Navigate(typeof(EasterPage));
            }
        }
    }

    private async void OnReportBugClick(object sender, RoutedEventArgs args) =>
        await LaunchBugReportAsync();

    private async void OnFeatureRequestClick(object sender, RoutedEventArgs args) =>
        await LaunchFeatureRequestAsync();

    private async void OnOtherIssuesClick(object sender, RoutedEventArgs args) =>
        await LaunchOtherIssuesAsync();

    private async void OnViewDiagnosticInfoClick(object sender, RoutedEventArgs args) =>
        await ShowDiagnosticInfoAsync();

    private async void OnCopyDiagnosticInfoClick(ContentDialog sender, ContentDialogButtonClickEventArgs args) =>
        await CopyDiagnosticInfoAsync();

    internal Task LaunchBugReportAsync()
    {
        var uri = IAppHost.TryGetService<DiagnosticService>()?.BuildBugReportUri()
            ?? new Uri(DiagnosticService.BugReportTemplateBaseUrl);
        return LaunchExternalUriAsync(uri);
    }

    internal Task LaunchFeatureRequestAsync() =>
        LaunchExternalUriAsync(DiagnosticService.FeatureRequestUri);

    internal Task LaunchOtherIssuesAsync() =>
        LaunchExternalUriAsync(DiagnosticService.DiscussionsUri);

    internal async Task ShowDiagnosticInfoAsync()
    {
        if (_isShowingDiagnosticDialog)
        {
            return;
        }

        DiagnosticInfoText = IAppHost.TryGetService<DiagnosticService>()?.GetDiagnosticInfo() ?? string.Empty;
        _isShowingDiagnosticDialog = true;
        try
        {
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362))
            {
                DiagnosticInfoDialog.XamlRoot = PageRoot.XamlRoot;
            }

            await DiagnosticInfoDialog.ShowAsync();
        }
        catch (Exception exception)
        {
            if (IsLoaded)
            {
                this.ShowErrorToast("无法显示诊断信息窗口", exception);
            }
        }
        finally
        {
            _isShowingDiagnosticDialog = false;
        }
    }

    internal async Task CopyDiagnosticInfoAsync()
    {
        var text = string.IsNullOrEmpty(DiagnosticInfoText)
            ? IAppHost.TryGetService<DiagnosticService>()?.GetDiagnosticInfo() ?? string.Empty
            : DiagnosticInfoText;
        try
        {
            await ClipboardHelper.CopyTextAsync(Dispatcher, text);
        }
        catch (Exception exception)
        {
            DispatchToast(() => this.ShowErrorToast("复制诊断信息失败", exception));
            return;
        }

        DispatchToast(() => this.ShowSuccessToast("已复制诊断信息"));
    }

    private void DispatchToast(Action showToast)
    {
        if (Dispatcher.HasThreadAccess)
        {
            if (IsLoaded)
            {
                showToast();
            }

            return;
        }

        _ = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
        {
            if (IsLoaded)
            {
                showToast();
            }
        });
    }

    private async void OnContributorsClick(object sender, RoutedEventArgs args)
    {
        await LaunchContributorsAsync();
    }

    internal Task LaunchContributorsAsync() =>
        LaunchExternalUriAsync(ContributorsUri);

    private static async Task LaunchExternalUriAsync(Uri uri)
    {
        try
        {
            await Launcher.LaunchUriAsync(uri);
        }
        catch
        {
        }
    }

    private void OnThirdPartyLibsClick(object sender, RoutedEventArgs args)
    {
        _thirdPartyLibs ??= DependenciesManifestLoader.LoadInstalled();
        var drawer = new ThirdPartyLibrariesDrawer();
        drawer.SetLibraries(_thirdPartyLibs);
        OpenDrawer(drawer, useGlobalDataContext: true);
    }
}
