using FluentIcons.Common;
using OhMyLockScreen.Core;
using OhMyLockScreen.Core.Abstractions.Services.Plugins;
using OhMyLockScreen.Core.Models.Plugins;
using OhMyLockScreen.Shared.Abstractions.Controls;
using OhMyLockScreen.Shared.Attributes;
using Week.Contracts;
using Windows.UI.Core;
using Windows.UI.Xaml;

namespace Week;

[SettingsPageInfo("dev.example.week.settings", "本周周数", Icon.Calendar)]
public sealed partial class WeekSettingsPage : SettingsPageBase
{
    public WeekSettingsPage() => InitializeComponent();

    private async void Query(object sender, RoutedEventArgs args)
    {
        QueryButton.IsEnabled = false;
        var dispatcher = Dispatcher;
        string text;
        try
        {
            var formatter = IAppHost.GetRequiredService<WeekFormatter>();
            var permissions = IAppHost.GetRequiredService<IFutariNoPluginRpc>();
            var status = await permissions.RequestFutariNoPluginAsync(formatter.PluginId).ConfigureAwait(false);
            text = status switch
            {
                FutariNoPluginStatus.Loaded => await IAppHost.GetRequiredService<IWeekService>()
                    .GetWeekSummaryAsync(CancellationToken.None).ConfigureAwait(false),
                FutariNoPluginStatus.PendingRestart => "已允许使用系统集成权限。请完整重启应用后再查询。",
                FutariNoPluginStatus.Deferred => "你选择了「稍后再说」。完整重启应用后可重新申请使用系统集成权限。",
                FutariNoPluginStatus.DesktopRequired => "请在解锁后从桌面重新查询。",
                FutariNoPluginStatus.Denied => "此插件未获准使用系统集成权限。可在插件详情中选择「管理权限」清除拒绝记录。",
                _ => "系统服务暂不可用，请稍后再试。"
            };
        }
        catch (Exception)
        {
            text = "无法连接到系统服务，请重试。";
        }

        await dispatcher.TryRunAsync(CoreDispatcherPriority.Normal, () =>
        {
            if (IsLoaded)
            {
                Result.Text = text;
                QueryButton.IsEnabled = true;
            }
        });
    }
}
