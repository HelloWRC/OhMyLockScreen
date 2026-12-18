namespace OhMyLockScreen.Core.Models.WallpaperEngine;

public static class WallpaperEngineLibraryProtocol
{
    public const string RequestDirectoryName = "WallpaperEngineLibrary";
    public const string AssetFile = "asset";

    internal static string GetDirectory(string localFolder, Guid requestId) =>
        Path.Combine(localFolder, RequestDirectoryName, requestId.ToString("N"));

    internal static bool IsStagingDirectory(string directory) =>
        Directory.Exists(directory) &&
        !File.GetAttributes(Path.GetDirectoryName(directory)!).HasFlag(FileAttributes.ReparsePoint) &&
        !File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint);

    internal static void ReleaseAssets(string localFolder, Guid requestId)
    {
        try
        {
            var directory = GetDirectory(localFolder, requestId);
            if (IsStagingDirectory(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine(error);
        }
    }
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
