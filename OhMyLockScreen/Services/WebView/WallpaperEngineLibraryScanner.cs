using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using OhMyLockScreen.Shared.Models.WallpaperEngine;

namespace OhMyLockScreen.Services.WebView;

internal static class WallpaperEngineLibraryScanner
{
    private static readonly string[] PreviewNames =
    [
        "preview.jpg", "preview.png", "preview.gif", "preview.webp",
        "thumbnail.jpg", "thumbnail.png", "thumbnail.webp",
        "poster.jpg", "poster.png", "poster.webp"
    ];

    internal static IEnumerable<string> DiscoverRoots(string? additionalDirectory)
    {
        if (!string.IsNullOrWhiteSpace(additionalDirectory))
        {
            if (!Directory.Exists(additionalDirectory))
            {
                throw new DirectoryNotFoundException("无法访问所选文件夹。");
            }

            yield return additionalDirectory;
        }

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        yield return Path.Combine(local, "WallpaperEngine", "projects", "myprojects");
        yield return Path.Combine(local, "WallpaperEngine", "projects", "defaultprojects");

        var steamPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
#if NATIVE_HOST
        if (Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null)
            is string steamPath && !string.IsNullOrWhiteSpace(steamPath))
        {
            steamPaths.Add(Path.GetFullPath(steamPath));
        }
#endif
        steamPaths.Add(Path.Combine(local, "Steam"));
        steamPaths.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Steam"));
        steamPaths.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam"));

        foreach (var library in steamPaths.SelectMany(GetSteamLibraries).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var apps = Path.Combine(library, "steamapps");
            yield return Path.Combine(apps, "workshop", "content", "431960");
            var projects = Path.Combine(apps, "common", "wallpaper_engine", "projects");
            yield return Path.Combine(projects, "myprojects");
            yield return Path.Combine(projects, "defaultprojects");
        }
    }

    internal static IEnumerable<string> GetSteamLibraries(string steam)
    {
        yield return steam;
        string[] lines;
        try
        {
            lines = File.ReadAllLines(Path.Combine(steam, "steamapps", "libraryfolders.vdf"));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            yield break;
        }

        foreach (var line in lines)
        {
            var match = Regex.Match(line, "^\\s*\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase);
            if (match.Success && Path.IsPathFullyQualified(match.Groups[1].Value))
            {
                yield return match.Groups[1].Value.Replace(@"\\", @"\");
            }
        }
    }

    internal static async Task<IReadOnlyList<WallpaperEngineLibraryItem>> ScanAsync(
        IEnumerable<string> roots, string cache, CancellationToken token)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var items = new List<WallpaperEngineLibraryItem>();
        foreach (var root in roots)
        {
            var pending = new Stack<string>();
            pending.Push(root);
            while (pending.TryPop(out var path))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
                    if (!seen.Add(directory) || !Directory.Exists(directory) || IsLink(directory))
                    {
                        continue;
                    }

                    if (!File.Exists(Path.Combine(directory, "project.json")))
                    {
                        foreach (var child in Directory.EnumerateDirectories(directory))
                        {
                            token.ThrowIfCancellationRequested();
                            pending.Push(child);
                        }

                        continue;
                    }

                    var item = await ReadProjectAsync(directory, token);
                    if (item == null)
                    {
                        continue;
                    }

                    string? preview = null;
                    if (item.PreviewPath is { } source)
                    {
                        var target = Path.Combine(cache, $"{items.Count}{Path.GetExtension(source)}");
                        try
                        {
                            await CopyFileAsync(source, target, token);
                            preview = target;
                        }
                        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                        {
                            // 缩略图不可读时仍允许导入项目。
                        }
                    }

                    items.Add(item with { PreviewPath = preview });
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException
                    or JsonException or ArgumentException or NotSupportedException)
                {
                    // 单个损坏或不可访问的订阅不影响同一库中的其它项目。
                }
            }
        }

        return items.OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    private static async Task<WallpaperEngineLibraryItem?> ReadProjectAsync(string directory, CancellationToken token)
    {
        var project = Path.Combine(directory, "project.json");
        if (IsLink(directory) || IsLink(project) || new FileInfo(project).Length > 2 * 1024 * 1024)
        {
            return null;
        }

        var json = await File.ReadAllTextAsync(project, token);
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions
        {
            AllowTrailingCommas = true,
            CommentHandling = JsonCommentHandling.Skip
        });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        string? Get(string name) =>
            root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                && value.GetString()?.Trim() is { Length: > 0 } text ? text : null;

        var kind = Get("type")?.ToLowerInvariant() switch
        {
            "video" => WallpaperEngineContentKind.Video,
            "web" => WallpaperEngineContentKind.Web,
            _ => (WallpaperEngineContentKind?)null
        };
        if (kind == null || ResolveFile(directory, Get("file")) is not { } entry)
        {
            return null;
        }

        var declaredPreview = Get("preview");
        var preview = (Path.GetExtension(declaredPreview)?.ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".gif" or ".webp"
                ? ResolveFile(directory, declaredPreview) : null)
            ?? PreviewNames.Select(name => ResolveFile(directory, name)).FirstOrDefault(path => path != null);
        return new WallpaperEngineLibraryItem(
            directory, kind.Value, Get("title") ?? Path.GetFileName(directory),
            Get("description") ?? "", Get("author") ?? Get("username") ?? "", Get("license") ?? "",
            preview, Path.GetRelativePath(directory, entry).Replace('\\', '/'));
    }

    private static string? ResolveFile(string directory, string? relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || relative.Contains(':'))
        {
            return null;
        }

        var path = directory;
        foreach (var part in relative.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".")
            {
                continue;
            }

            if (part == ".." || part.EndsWith(' ') || part.EndsWith('.') || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                return null;
            }

            path = Path.Combine(path, part);
            if (!Path.Exists(path) || IsLink(path))
            {
                return null;
            }
        }

        return File.Exists(path) ? path : null;
    }

    internal static async Task<WallpaperEngineLibraryItem> StageAsync(
        string directory, string cache, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Path.IsPathFullyQualified(directory) || new DirectoryInfo(directory).Parent == null)
        {
            throw new InvalidDataException("壁纸项目目录无效。");
        }

        var item = await ReadProjectAsync(directory, token)
            ?? throw new InvalidDataException("壁纸项目无效或入口文件已移除。");
        var destination = Path.Combine(cache, WallpaperEngineLibraryProtocol.AssetFile);
        if (item.Kind == WallpaperEngineContentKind.Video)
        {
            await CopyFileAsync(Path.Combine(directory, item.EntryFile), destination, token);
        }
        else
        {
            await using var output = File.Open(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            using var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var pending = new Stack<string>();
            pending.Push(directory);
            while (pending.TryPop(out var current))
            {
                if (IsLink(current))
                {
                    throw new InvalidDataException("网页壁纸不能包含链接。");
                }

                foreach (var path in Directory.EnumerateFileSystemEntries(current))
                {
                    token.ThrowIfCancellationRequested();
                    if (IsLink(path))
                    {
                        throw new InvalidDataException("网页壁纸不能包含链接。");
                    }

                    if (Directory.Exists(path))
                    {
                        pending.Push(path);
                        continue;
                    }

                    var relative = Path.GetRelativePath(directory, path).Replace('\\', '/');
                    if (Path.IsPathRooted(relative) || relative.StartsWith("../", StringComparison.Ordinal)
                        || !paths.Add(relative))
                    {
                        throw new InvalidDataException("网页壁纸包含无效或重复的文件路径。");
                    }

                    var entry = archive.CreateEntry(relative, CompressionLevel.Fastest);
                    await using var source = File.OpenRead(path);
                    await using var target = await entry.OpenAsync(token);
                    await source.CopyToAsync(target, token);
                }
            }
        }

        return item with { PreviewPath = null };
    }

    private static bool IsLink(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    private static async Task CopyFileAsync(string source, string destination, CancellationToken token)
    {
        await using var input = File.OpenRead(source);
        await using var output = File.Open(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await input.CopyToAsync(output, token);
    }
}
