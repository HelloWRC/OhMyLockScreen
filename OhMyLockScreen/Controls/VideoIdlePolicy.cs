using System.Reactive.Linq;
using DynamicData.Binding;
using OhMyLockScreen.Core;
using OhMyLockScreen.Models;
using OhMyLockScreen.Services;
using OhMyLockScreen.Services.SystemStatus;
using OhMyLockScreen.Shared.Abstractions.Services.SystemStatus;

namespace OhMyLockScreen.Controls;

internal static class VideoIdlePolicy
{
    // A null timeout keeps looping. Subscribe only while a video is on screen.
    internal static IObservable<TimeSpan?>? Observe()
    {
        var service = IAppHost.TryGetService<SettingsService>();
        var status = IAppHost.TryGetService<ISystemStatusService>();
        if (service == null)
        {
            return null;
        }

        var modes = service.WhenValueChanged(source => source.Settings.VideoIdlePauseMode);
        var minutes = service.WhenValueChanged(source => source.Settings.VideoIdleTimeoutMinutes);
        var enabled = Observable.Switch(modes.Select(mode => mode switch
        {
            VideoIdlePauseMode.Always => Observable.Return(true),
            VideoIdlePauseMode.OnBattery when status != null => status.ObserveOnBattery(),
            _ => Observable.Return(false)
        }));
        return enabled.CombineLatest(minutes, (active, value) => active ? TimeSpan.FromMinutes(value) : (TimeSpan?)null)
            .DistinctUntilChanged();
    }
}
