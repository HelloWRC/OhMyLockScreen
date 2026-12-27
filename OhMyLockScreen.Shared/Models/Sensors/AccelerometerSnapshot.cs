using System.Numerics;

namespace OhMyLockScreen.Shared.Models.Sensors;

/// <summary>三轴加速度读数快照（单位为重力加速度 g）。</summary>
public sealed record AccelerometerSnapshot
{
    public static AccelerometerSnapshot Unavailable { get; } = new();

    public bool IsAvailable { get; init; }

    public Vector3 Acceleration { get; init; }

    public DateTimeOffset Timestamp { get; init; }
}
