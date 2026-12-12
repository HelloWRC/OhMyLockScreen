using System.Text.Json;

namespace OhMyLockScreen.Shared.Models.WallpaperEngine;

public static class WallpaperEngineLibraryProtocol
{
    public const string ParameterGroupId = "WallpaperEngineLibrary";
    public const string CommandLineArgument = "--wallpaper-engine-library";
    public const string RequestDirectoryName = "WallpaperEngineLibrary";
    public const string RequestFile = "request.json";
    public const string ActiveFile = "processing.json";
    public const string ResponseFile = "response.json";
    public const string AssetFile = "asset";
    public static JsonSerializerOptions JsonOptions { get; } = new(JsonSerializerDefaults.Web);
}

public enum WallpaperEngineContentKind
{
    Video,
    Web
}

public sealed record WallpaperEngineLibraryItem(
    string ProjectDirectoryPath,
    WallpaperEngineContentKind Kind,
    string Name,
    string Description,
    string Author,
    string License,
    string? PreviewPath,
    string EntryFile);

public sealed record WallpaperEngineLibraryRequest(
    Guid RequestId,
    string? AdditionalDirectory,
    string? SelectedProject);

public sealed record WallpaperEngineLibraryResponse(
    Guid RequestId,
    IReadOnlyList<WallpaperEngineLibraryItem> Items,
    string? Error = null);
