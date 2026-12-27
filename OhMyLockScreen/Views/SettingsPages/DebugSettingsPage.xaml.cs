using FluentIcons.Common;
using OhMyLockScreen.Models;
using OhMyLockScreen.Services;
using OhMyLockScreen.Services.Diagnostics;
using OhMyLockScreen.Core;
using OhMyLockScreen.Shared.Abstractions.Controls;
using OhMyLockScreen.Shared.Attributes;
using OhMyLockScreen.Shared.Enums.SettingsPages;
using Windows.UI.Xaml;

namespace OhMyLockScreen.Views.SettingsPages;

[SettingsPageInfo("debug", "调试", Icon.Bug, SettingsPageCategory.Debug)]
public sealed partial class DebugSettingsPage : SettingsPageBase
{
    private readonly SettingsService _settingsService = IAppHost.GetRequiredService<SettingsService>();

    public Settings Settings => _settingsService.Settings;

    public DebugSettingsPage()
    {
        InitializeComponent();
    }

    private void OnWinRtErrorClick(object sender, RoutedEventArgs args) =>
        DebugExceptionTriggers.ReportWinRtError(parseXaml: false);

    private void OnXamlParseErrorClick(object sender, RoutedEventArgs args) =>
        DebugExceptionTriggers.ReportWinRtError(parseXaml: true);

    private void OnLayoutCycleClick(object sender, RoutedEventArgs args) =>
        DebugExceptionTriggers.TriggerLayoutCycle(LayoutCycleTarget);

    private void OnCrashClick(object sender, RoutedEventArgs args)
    {
        TriggerCrash();
    }

    private async void OnDelayCrashClick(object sender, RoutedEventArgs args)
    {
        await TriggerDelayedCrashAsync();
    }

    private void OnCrashOnTaskClick(object sender, RoutedEventArgs args)
    {
        TriggerTaskCrash();
    }

    private void OnCrashOnThreadClick(object sender, RoutedEventArgs args)
    {
        TriggerThreadCrash();
    }

    private void OnFailFastClick(object sender, RoutedEventArgs args)
    {
        Environment.FailFast("debug");
    }

    internal static void TriggerCrash() => throw new Exception("Crash test.");

    internal static async Task TriggerDelayedCrashAsync()
    {
        await Task.Delay(3000);
        throw new Exception("Crash test.");
    }

    internal static Task TriggerTaskCrash() =>
        Task.Run(() => throw new Exception("Crash test."));

    internal static void TriggerThreadCrash()
    {
        var thread = new Thread(() => throw new Exception("Crash test."));
        thread.Start();
    }
}
