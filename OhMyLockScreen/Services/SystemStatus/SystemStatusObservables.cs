using System.Reactive.Linq;
using OhMyLockScreen.Shared.Abstractions.Services.SystemStatus;
using OhMyLockScreen.Shared.Models.SystemStatus;

namespace OhMyLockScreen.Services.SystemStatus;

internal static class SystemStatusObservables
{
    public static IObservable<bool> ObserveOnBattery(this ISystemStatusService status) =>
        Observable.Using(() => status.Acquire(SystemStatusKind.Battery), _ =>
            Observable.FromEventPattern<SystemStatusChangedEventArgs>(
                    handler => status.Changed += handler,
                    handler => status.Changed -= handler)
                .Where(change => change.EventArgs.Kind == SystemStatusKind.Battery)
                .Select(_ => IsOnBattery(status))
                .StartWith(IsOnBattery(status))
                .DistinctUntilChanged());

    private static bool IsOnBattery(ISystemStatusService status) =>
        status.GetState(SystemStatusKind.Battery) is
        {
            Availability: SystemStatusAvailability.Available,
            IsPluggedIn: false
        };
}
