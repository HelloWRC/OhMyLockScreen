using Microsoft.Extensions.Logging;
using OhMyLockScreen.Models;
using OhMyLockScreen.Services;
using OhMyLockScreen.Services.Scene;
using OhMyLockScreen.Shared;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using OhMyLockScreen.Shared.Helpers.UI;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace OhMyLockScreen.Views;

public sealed partial class OobePage : Page
{
    private static readonly Uri GuideUri = new("https://github.com/HelloWRC/OhMyLockScreen/blob/master/docs/activating-lockscreen.md");
    private readonly UISettings _uiSettings = new();
    private bool _completing;

    public Settings Settings { get; } = IAppHost.GetRequiredService<SettingsService>().Settings;

    public OobePage()
    {
        InitializeComponent();
    }

    private async void OnLoaded(object sender, RoutedEventArgs args)
    {
        if (StartupTelemetry.TryMarkPageLoaded(nameof(OobePage)))
        {
            using (StartupTelemetry.BeginStage(StartupTelemetry.StageOobeLoaded, "OOBE first frame loaded"))
            {
            }

            StartupTelemetry.Complete(
                StartupTelemetry.OutcomeOk,
                Sentry.SpanStatus.Ok,
                logger: IAppHost.TryGetService<ILogger<App>>());
        }

        SystemNavigationManager.GetForCurrentView().AppViewBackButtonVisibility = AppViewBackButtonVisibility.Collapsed;
        if (!_uiSettings.AnimationsEnabled || Welcome.Visibility != Visibility.Visible)
        {
            return;
        }

        var dispatcher = Dispatcher;
        Welcome.Opacity = 0;
        StaticLogo.Opacity = 0;
        try
        {
            await LogoSource.SetSourceAsync(new Uri("ms-appx:///Assets/Lotties/Logo_Entrance.json"));
            IAsyncAction? playback = null;
            await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                if (!IsLoaded || Welcome.Visibility != Visibility.Visible || !_uiSettings.AnimationsEnabled)
                {
                    return;
                }

                Welcome.Opacity = 1;
                WelcomeEntrance.Begin();
                if (LogoPlayer.IsAnimatedVisualLoaded)
                {
                    LogoPlayer.Opacity = 1;
                    playback = LogoPlayer.PlayAsync(0, 1, false);
                }
            });
            if (playback != null)
            {
                await playback;
            }
        }
        catch (Exception exception)
        {
            System.Diagnostics.Debug.WriteLine($"无法播放欢迎动画：{exception}");
        }
        finally
        {
            await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                if (IsLoaded && Welcome.Visibility == Visibility.Visible)
                {
                    Welcome.Opacity = 1;
                    ShowStaticLogo();
                }
            });
        }
    }

    private void ShowStaticLogo()
    {
        StaticLogo.Opacity = 1;
        LogoPlayer.Opacity = 0;
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        LogoPlayer.Stop();
        WelcomeEntrance.Stop();
        StepTransition.Stop();
    }

    private void OnNextClick(object sender, RoutedEventArgs args)
    {
        if (Agreement.IsChecked == true)
        {
            ShowStep(Provider, GuideButton);
        }
    }

    private async void OnOpenGuideClick(object sender, RoutedEventArgs args)
    {
        var dispatcher = Dispatcher;
        GuideButton.IsEnabled = false;
        NotNowButton.IsEnabled = false;
        bool opened = false;
        try
        {
            opened = await Launcher.LaunchUriAsync(GuideUri);
        }
        catch (Exception exception)
        {
            System.Diagnostics.Debug.WriteLine($"无法打开启用指南：{exception}");
        }

        await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
        {
            if (!IsLoaded)
            {
                return;
            }

            GuideButton.IsEnabled = true;
            NotNowButton.IsEnabled = true;
            if (opened)
            {
                ShowStep(Finish, CreateCard);
            }
            else
            {
                this.ShowErrorToast("无法打开启用指南，请重试或选择“暂时不用”。");
            }
        });
    }

    private void OnNotNowClick(object sender, RoutedEventArgs args) => ShowStep(Finish, CreateCard);

    private void ShowStep(StackPanel step, Control focusTarget)
    {
        var previous = Logo.TransformToVisual(this).TransformPoint(new Point());
        LogoPlayer.Stop();
        ShowStaticLogo();
        WelcomeEntrance.Stop();
        StepTransition.Stop();
        Welcome.Visibility = Visibility.Collapsed;
        ProviderIcons.Visibility = Provider.Visibility = step == Provider ? Visibility.Visible : Visibility.Collapsed;
        Finish.Visibility = step == Finish ? Visibility.Visible : Visibility.Collapsed;
        focusTarget.Focus(FocusState.Programmatic);
        if (_uiSettings.AnimationsEnabled)
        {
            UpdateLayout();
            var current = Logo.TransformToVisual(this).TransformPoint(new Point());
            MoveLogoX.From = previous.X - current.X;
            MoveLogoY.From = previous.Y - current.Y;
            StepTransition.Begin();
        }
    }

    private void OnSkipClick(object sender, RoutedEventArgs args) => Complete(OobeAction.Explore);
    private void OnCreateClick(object sender, RoutedEventArgs args) => Complete(OobeAction.CreateScene);
    private void OnImportClick(object sender, RoutedEventArgs args) => Complete(OobeAction.ImportWallpaper);
    private void OnShowcaseClick(object sender, RoutedEventArgs args) => Complete(OobeAction.OpenShowcase);

    private void Complete(OobeAction action)
    {
        if (_completing || Agreement.IsChecked != true || !IsLoaded)
        {
            return;
        }

        _completing = true;
        try
        {
            var imports = IAppHost.GetRequiredService<ScenePackageImportQueue>();
            DesktopNavigation.CompleteOobe(Frame, Settings, IAppHost.GetRequiredService<ISceneService>(),
                action, imports.HasPending(Window.Current));
        }
        catch (Exception exception)
        {
            _completing = false;
            this.ShowErrorToast("无法完成首次使用引导", exception);
        }
    }
}
