namespace OhMyLockScreen.Models.Mcp;

public sealed record ComponentListItem(
    string Id,
    string Name,
    string Description,
    bool IsContainer,
    bool HasSettings,
    string? SettingsTypeDiscriminator,
    string? ClrTypeName,
    bool HasDefaultFeatures);

public sealed record ComponentListToolResult(IReadOnlyList<ComponentListItem> Components);

public sealed record FeatureListItem(
    string Id,
    string Name,
    string Description,
    string TargetTypeName,
    IReadOnlyList<string> Targets,
    bool HasSettings,
    string? SettingsTypeDiscriminator,
    string? ClrTypeName);

public sealed record FeatureListToolResult(IReadOnlyList<FeatureListItem> Features);

public sealed record RuleListItem(
    string Id,
    string Name,
    bool HasSettings,
    string? SettingsTypeDiscriminator,
    string? ClrTypeName);

public sealed record RuleListToolResult(IReadOnlyList<RuleListItem> Rules);

public sealed record UploadBlobToolResult(
    string BlobId,
    string SceneId,
    int ByteLength,
    string? Uri);

public sealed record ScreenshotMetadataToolResult(
    string SceneId,
    int LogicalWidth,
    int LogicalHeight,
    int PixelWidth,
    int PixelHeight,
    string MimeType,
    int ByteLength);
