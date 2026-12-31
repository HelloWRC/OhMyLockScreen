using System.Reactive.Linq;
using DynamicData.Binding;
using Microsoft.Extensions.DependencyInjection;
using OhMyLockScreen.Models;
using OhMyLockScreen.Services.SystemStatus;
using OhMyLockScreen.Shared.Abstractions.Services.SystemStatus;

namespace OhMyLockScreen.Services.Scripting.Drivers;

internal static class JsDriverFrameRatePolicy
{
    public static IObservable<int> Observe(IServiceProvider services)
    {
        if (services.GetService<SettingsService>() is not { } settings)
        {
            return Observable.Return(0);
        }

        var pluggedIn = settings.WhenValueChanged(source => source.Settings.JsDriverFrameRatePluggedIn);
        var onBattery = settings.WhenValueChanged(source => source.Settings.JsDriverFrameRateOnBattery);
        var usingBattery = services.GetService<ISystemStatusService>()?.ObserveOnBattery() ?? Observable.Return(false);
        return Observable.CombineLatest(pluggedIn, onBattery, usingBattery,
            (ac, battery, unplugged) => (unplugged ? battery : ac) switch
            {
                JsDriverFrameRate.Fps60 => 60,
                JsDriverFrameRate.Fps30 => 30,
                _ => 0
            }).DistinctUntilChanged();
    }
}
