using Microsoft.Extensions.Logging;
using OhMyLockScreen.Shared.Abstractions.Services.SystemStatus;
using OhMyLockScreen.Shared.Models.SystemStatus;
using System.Reactive.Disposables;
using Windows.Networking.Connectivity;
using Windows.System.Power;

namespace OhMyLockScreen.Services.SystemStatus;

public sealed class WindowsSystemStatusSource(ILogger<WindowsSystemStatusSource> logger, TimeProvider? clock = null) : ISystemStatusSource
{
    private static readonly TimeSpan SignalInterval = TimeSpan.FromSeconds(5);

    public IDisposable Watch(SystemStatusKind kind, Action<SystemStatusSnapshot> publish)
    {
        void ReportFailure(Exception exception)
        {
            logger.LogWarning(exception, "无法读取系统状态 {Kind}", kind);
            publish(SystemStatusSnapshot.Unavailable);
        }

        if (kind == SystemStatusKind.Bluetooth)
        {
            return new BluetoothStatusObserver(publish, ReportFailure);
        }

        if (kind == SystemStatusKind.Volume)
        {
            return new AudioVolumeObserver(publish, ReportFailure);
        }

        var sync = new object();
        var stopped = false;
        ITimer? signalTimer = null;

        void Refresh(ITimer? tick = null)
        {
            lock (sync)
            {
                // A disposed timer can still have a callback queued from an earlier connection.
                if (stopped || (tick != null && tick != signalTimer))
                {
                    return;
                }

                try
                {
                    var state = kind == SystemStatusKind.Battery ? ReadBattery() : ReadNetwork();
                    if (state.NetworkKind is SystemNetworkKind.WiFi or SystemNetworkKind.Cellular)
                    {
                        if (signalTimer == null)
                        {
                            ITimer? timer = null;
                            timer = (clock ?? TimeProvider.System).CreateTimer(
                                _ => Refresh(timer), null, SignalInterval, SignalInterval);
                            signalTimer = timer;
                        }
                    }
                    else
                    {
                        signalTimer?.Dispose();
                        signalTimer = null;
                    }

                    publish(state);
                }
                catch (Exception exception)
                {
                    ReportFailure(exception);
                }
            }
        }

        void Stop()
        {
            lock (sync)
            {
                stopped = true;
                signalTimer?.Dispose();
                signalTimer = null;
            }
        }

        if (kind == SystemStatusKind.Battery)
        {
            void Changed(object? sender, object args) => Refresh();
            PowerManager.BatteryStatusChanged += Changed;
            PowerManager.RemainingChargePercentChanged += Changed;
            PowerManager.PowerSupplyStatusChanged += Changed;
            PowerManager.EnergySaverStatusChanged += Changed;
            Refresh();
            return Disposable.Create(() =>
            {
                Stop();
                PowerManager.BatteryStatusChanged -= Changed;
                PowerManager.RemainingChargePercentChanged -= Changed;
                PowerManager.PowerSupplyStatusChanged -= Changed;
                PowerManager.EnergySaverStatusChanged -= Changed;
            });
        }

        void NetworkChanged(object sender) => Refresh();
        NetworkInformation.NetworkStatusChanged += NetworkChanged;
        Refresh();
        return Disposable.Create(() =>
        {
            Stop();
            NetworkInformation.NetworkStatusChanged -= NetworkChanged;
        });
    }

    private static SystemStatusSnapshot ReadBattery() => new()
    {
        Availability = PowerManager.BatteryStatus == BatteryStatus.NotPresent
            ? SystemStatusAvailability.Missing : SystemStatusAvailability.Available,
        Percent = PowerManager.RemainingChargePercent,
        IsCharging = PowerManager.BatteryStatus == BatteryStatus.Charging,
        IsPluggedIn = PowerManager.PowerSupplyStatus != PowerSupplyStatus.NotPresent,
        IsEnergySaverOn = PowerManager.EnergySaverStatus == EnergySaverStatus.On
    };

    private static SystemStatusSnapshot ReadNetwork()
    {
        var profile = NetworkInformation.GetInternetConnectionProfile();
        if (profile == null || profile.GetNetworkConnectivityLevel() == NetworkConnectivityLevel.None)
        {
            profile = null;
        }

        if (profile == null || GetNetworkKind(profile) == SystemNetworkKind.Unknown)
        {
            // A VPN/TUN can be the default route without describing the underlying connection.
            // Prefer an active, recognized connection; retain the default if none is available.
            var connected = NetworkInformation.GetConnectionProfiles()
                .Where(candidate => candidate.GetNetworkConnectivityLevel() != NetworkConnectivityLevel.None)
                .OrderByDescending(candidate => candidate.GetNetworkConnectivityLevel())
                .ToArray();
            profile = connected.FirstOrDefault(candidate => GetNetworkKind(candidate) != SystemNetworkKind.Unknown)
                ?? profile ?? connected.FirstOrDefault();
        }

        if (profile == null)
        {
            return new SystemStatusSnapshot { Availability = SystemStatusAvailability.Disconnected };
        }

        var name = profile.IsWlanConnectionProfile ? profile.WlanConnectionProfileDetails?.GetConnectedSsid() : null;
        var kind = GetNetworkKind(profile);
        return new SystemStatusSnapshot
        {
            Availability = SystemStatusAvailability.Available,
            NetworkName = string.IsNullOrWhiteSpace(name) ? profile.ProfileName : name,
            NetworkKind = kind,
            SignalBars = kind is SystemNetworkKind.WiFi or SystemNetworkKind.Cellular ? ReadSignalBars(profile) : null
        };
    }

    private static byte? ReadSignalBars(ConnectionProfile profile)
    {
        try
        {
            return profile.GetSignalBars();
        }
        catch (Exception)
        {
            // Signal strength is optional even when the connection itself is usable.
            return null;
        }
    }

    private static SystemNetworkKind GetNetworkKind(ConnectionProfile profile)
    {
        if (profile.IsWlanConnectionProfile)
        {
            return SystemNetworkKind.WiFi;
        }

        if (profile.IsWwanConnectionProfile)
        {
            return SystemNetworkKind.Cellular;
        }

        return profile.NetworkAdapter?.IanaInterfaceType switch
        {
            6 => SystemNetworkKind.Ethernet,
            71 => SystemNetworkKind.WiFi,
            243 or 244 => SystemNetworkKind.Cellular,
            _ => SystemNetworkKind.Unknown
        };
    }
}
