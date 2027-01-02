using System.Text.Json.Serialization;
using OhMyLockScreen.Shared.Helpers.Serialization;

namespace OhMyLockScreen.Models.Display;

/// <summary>跨重启、接口变更与显示编号重排稳定标识一台物理显示器。</summary>
public sealed class MonitorIdentity
{
    public string DevicePath { get; set; } = string.Empty;
    public ushort EdidManufacturerId { get; set; }
    public ushort EdidProductCodeId { get; set; }
    public string? EdidSerialNumber { get; set; }
    public string FriendlyName { get; set; } = string.Empty;
    public string? ConnectorSignature { get; set; }
    public string? FallbackDeviceName { get; set; }
    public int LastKnownWidth { get; set; }
    public int LastKnownHeight { get; set; }

    public bool HasEdidIds => EdidManufacturerId != 0 || EdidProductCodeId != 0;

    public MonitorIdentity Clone() => new()
    {
        DevicePath = DevicePath,
        EdidManufacturerId = EdidManufacturerId,
        EdidProductCodeId = EdidProductCodeId,
        EdidSerialNumber = EdidSerialNumber,
        FriendlyName = FriendlyName,
        ConnectorSignature = ConnectorSignature,
        FallbackDeviceName = FallbackDeviceName,
        LastKnownWidth = LastKnownWidth,
        LastKnownHeight = LastKnownHeight
    };

    public static string NormalizeDevicePath(string? path) =>
        string.IsNullOrWhiteSpace(path) ? string.Empty : path.Trim().ToUpperInvariant();

    public static string? NormalizeSerial(string? serial) =>
        string.IsNullOrWhiteSpace(serial) ? null : serial.Trim().ToUpperInvariant();
}

/// <summary>单台显示器的锁屏场景绑定记录。</summary>
public sealed class MonitorSceneBinding
{
    public MonitorIdentity Monitor { get; set; } = new();

    /// <summary>绑定的场景 ID；null 表示该副显示器不显示任何场景。</summary>
    [JsonConverter(typeof(SceneIdJsonConverter))]
    public Guid? SceneId { get; set; }

    public MonitorSceneBinding Clone() => new()
    {
        Monitor = Monitor.Clone(),
        SceneId = SceneId
    };
}

/// <summary>应用内保存的命名多显示器场景绑定配置方案。</summary>
public sealed class MonitorBindingProfile
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public List<MonitorSceneBinding> Bindings { get; set; } = [];

    public MonitorBindingProfile Clone() => new()
    {
        Id = Id,
        Name = Name,
        Bindings = Bindings.Select(static binding => binding.Clone()).ToList()
    };
}

/// <summary>运行时活动显示器的几何、DPI 与稳定标识快照。</summary>
public sealed record DisplayMonitorInfo(
    nint Handle,
    string DeviceName,
    int DisplayIndex,
    string FriendlyName,
    bool IsPrimary,
    int Left,
    int Top,
    int Right,
    int Bottom,
    uint DpiX,
    uint DpiY,
    MonitorIdentity Identity)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;

    public string DisplayTitle =>
        string.IsNullOrWhiteSpace(FriendlyName)
            ? $"显示器 {DisplayIndex}"
            : FriendlyName;

    public string ResolutionText => $"{Width}×{Height}";
}

/// <summary>加载配置方案后的执行摘要。</summary>
public sealed record MonitorProfileLoadResult(
    string ProfileName,
    int AppliedMonitorCount,
    int MissingSceneCount,
    int UnmatchedProfileMonitorCount);
