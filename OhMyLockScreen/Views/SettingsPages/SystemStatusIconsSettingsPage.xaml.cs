using FluentIcons.Common;
using OhMyLockScreen.Services.SystemStatus;
using OhMyLockScreen.Shared.Abstractions.Controls;
using OhMyLockScreen.Shared.Attributes;
using OhMyLockScreen.Shared.Enums.SettingsPages;
using OhMyLockScreen.Shared.Models.SystemStatus;

namespace OhMyLockScreen.Views.SettingsPages;

[SettingsPageInfo("system-status-icons", "系统状态图标", Icon.Battery5, SettingsPageCategory.Debug)]
public sealed partial class SystemStatusIconsSettingsPage : SettingsPageBase
{
    public IReadOnlyList<SystemStatusIconGroup> Groups { get; } = CreateGroups();

    public SystemStatusIconsSettingsPage()
    {
        InitializeComponent();
    }

    private static SystemStatusIconGroup[] CreateGroups()
    {
        var available = new SystemStatusSnapshot { Availability = SystemStatusAvailability.Available };
        var missing = new SystemStatusSnapshot { Availability = SystemStatusAvailability.Missing };

        SystemStatusIconSample[] BatteryLevels(bool charging) =>
            Enumerable.Range(0, 11).Select(level => new SystemStatusIconSample(
                $"{level * 10}%", SystemStatusKind.Battery, available with { Percent = level * 10, IsCharging = charging }))
                .ToArray();

        SystemStatusIconSample Signal(SystemNetworkKind kind, byte bars) =>
            new($"{bars} 格", SystemStatusKind.Network, available with { NetworkKind = kind, SignalBars = bars });

        return
        [
            new("电池放电", BatteryLevels(false)),
            new("充电中或接电未充电", BatteryLevels(true)),
            new("其他电池状态",
            [
                new("节电模式", SystemStatusKind.Battery, available with { IsEnergySaverOn = true }),
                new("无电池或不可用", SystemStatusKind.Battery, missing)
            ]),
            new("Wi-Fi",
            [
                .. Enumerable.Range(1, 4).Select(bars => Signal(SystemNetworkKind.WiFi, (byte)bars)),
                new("信号未知", SystemStatusKind.Network, available with { NetworkKind = SystemNetworkKind.WiFi })
            ]),
            new("蜂窝网络", Enumerable.Range(1, 5).Select(bars => Signal(SystemNetworkKind.Cellular, (byte)bars)).ToArray()),
            new("其他网络状态",
            [
                new("以太网", SystemStatusKind.Network, available with { NetworkKind = SystemNetworkKind.Ethernet }),
                new("未知网络", SystemStatusKind.Network, available),
                new("未连接网络", SystemStatusKind.Network, new() { Availability = SystemStatusAvailability.Disconnected }),
                new("状态不可用", SystemStatusKind.Network, SystemStatusSnapshot.Unavailable)
            ]),
            new("音量",
            [
                new("0%", SystemStatusKind.Volume, available),
                new("1% – 33%", SystemStatusKind.Volume, available with { Percent = 20 }),
                new("34% – 100%", SystemStatusKind.Volume, available with { Percent = 80 }),
                new("静音", SystemStatusKind.Volume, available with { IsMuted = true }),
                new("无音频输出设备", SystemStatusKind.Volume, missing)
            ]),
            new("蓝牙",
            [
                new("未连接设备", SystemStatusKind.Bluetooth, available),
                new("已连接设备", SystemStatusKind.Bluetooth, available with { ConnectedDeviceCount = 1 }),
                new("已关闭或无适配器", SystemStatusKind.Bluetooth, missing)
            ])
        ];
    }
}

public sealed record SystemStatusIconGroup(string Title, SystemStatusIconSample[] Items);

public sealed class SystemStatusIconSample(string label, SystemStatusKind kind, SystemStatusSnapshot snapshot)
{
    public string Label { get; } = label;
    public SystemStatusPresentation Display { get; } = SystemStatusPresentation.Create(kind, snapshot);
    public string IconName => Display.Icon.ToString();
}
