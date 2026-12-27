using System.Numerics;

namespace OhMyLockScreen.Shared.Models.Sensors;

/// <summary>加速度计读数坐标系对应的显示方向（与 DisplayOrientations 枚举值对应）。</summary>
public enum AccelerometerOrientation
{
    None = 0,
    Landscape = 1,
    Portrait = 2,
    LandscapeFlipped = 4,
    PortraitFlipped = 8
}

/// <summary>三轴加速度读数快照（单位为重力加速度 g）。</summary>
public sealed record AccelerometerSnapshot
{
    public static AccelerometerSnapshot Unavailable { get; } = new();

    public bool IsAvailable { get; init; }

    public Vector3 Acceleration { get; init; }

    public DateTimeOffset Timestamp { get; init; }

    /// <summary>当前读数坐标系对应的显示方向；实际显示方向变化（含 180° 翻转）时会改变。</summary>
    public AccelerometerOrientation Orientation { get; init; }
}
