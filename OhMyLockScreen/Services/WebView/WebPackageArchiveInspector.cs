using System.Collections.ObjectModel;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using FluentIcons.Common;
using OhMyLockScreen.Models.Scene;
using Windows.UI.Xaml.Data;

namespace OhMyLockScreen.Services.WebView;

[Bindable]
public sealed partial class WebPackageTreeNode : ObservableObject
{
    public WebPackageTreeNode(string name, string relativePath, bool isDirectory, bool isHtmlFile)
    {
        Name = name;
        RelativePath = relativePath;
        IsDirectory = isDirectory;
        IsHtmlFile = isHtmlFile;
        Icon = isDirectory
            ? Icon.Folder
            : isHtmlFile
                ? Icon.Code
                : Icon.Document;
    }

    public string Name { get; }

    public string RelativePath { get; }

    public bool IsDirectory { get; }

    public bool IsHtmlFile { get; }

    public Icon Icon { get; }

    [ObservableProperty]
    private bool _isExpanded;

    public ObservableCollection<WebPackageTreeNode> Children { get; } = [];
}

public sealed class WebPackageInspectionResult
{
    private readonly IReadOnlyDictionary<string, (string EntryFullName, string NormalizedPath)> _exactLookup;
    private readonly IReadOnlyDictionary<string, (string EntryFullName, string NormalizedPath)> _caseInsensitiveLookup;

    internal WebPackageInspectionResult(
        IReadOnlyList<string> files,
        IReadOnlyDictionary<string, (string EntryFullName, string NormalizedPath)> exactLookup,
        IReadOnlyDictionary<string, (string EntryFullName, string NormalizedPath)> caseInsensitiveLookup,
        IReadOnlyList<WebPackageTreeNode> rootNodes,
        WallpaperEngineProjectInfo? wallpaperEngineProject,
        string? defaultEntryFile)
    {
        Files = files;
        _exactLookup = exactLookup;
        _caseInsensitiveLookup = caseInsensitiveLookup;
        RootNodes = rootNodes;
        WallpaperEngineProject = wallpaperEngineProject;
        DefaultEntryFile = defaultEntryFile;
    }

    public IReadOnlyList<string> Files { get; }

    public IReadOnlyList<WebPackageTreeNode> RootNodes { get; }

    public WallpaperEngineProjectInfo? WallpaperEngineProject { get; }

    public string? DefaultEntryFile { get; }

    public bool IsWallpaperEngineWebWallpaper => WallpaperEngineProject != null;

    public bool HasEntry(string? relativePath) => TryResolveEntry(relativePath, out _, out _);

    public bool TryResolveEntry(string? relativePath, out string entryFullName, out string normalizedPath)
    {
        entryFullName = string.Empty;
        normalizedPath = string.Empty;
        if (WebView2ComponentSettings.NormalizeEntryPath(relativePath) is not { } normalized)
        {
            return false;
        }

        if (_exactLookup.TryGetValue(normalized, out var exact))
        {
            entryFullName = exact.EntryFullName;
            normalizedPath = exact.NormalizedPath;
            return true;
        }

        if (_caseInsensitiveLookup.TryGetValue(normalized, out var insensitive))
        {
            entryFullName = insensitive.EntryFullName;
            normalizedPath = insensitive.NormalizedPath;
            return true;
        }

        return false;
    }
}

public static class WebPackageArchiveInspector
{
    private const int MaxProjectJsonBytes = 2 * 1024 * 1024;
    private static readonly JsonDocumentOptions ProjectJsonOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip
    };

    public static WebPackageInspectionResult InspectFile(string zipFilePath)
    {
        if (string.IsNullOrWhiteSpace(zipFilePath) || !File.Exists(zipFilePath))
        {
            throw new FileNotFoundException("本地网页资源包文件不存在。", zipFilePath);
        }

        using var stream = new FileStream(zipFilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Inspect(stream);
    }

    public static WebPackageInspectionResult Inspect(Stream zipStream)
    {
        ArgumentNullException.ThrowIfNull(zipStream);

        ZipArchive archive;
        try
        {
            archive = new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: true);
        }
        catch (InvalidDataException exception)
        {
            throw new InvalidDataException("所选文件不是有效的 ZIP 网页资源包。", exception);
        }

        using (archive)
        {
            var exactLookup = new Dictionary<string, (string EntryFullName, string NormalizedPath)>(StringComparer.Ordinal);
            var caseInsensitiveLookup = new Dictionary<string, (string EntryFullName, string NormalizedPath)>(StringComparer.OrdinalIgnoreCase);
            var files = new List<string>();
            var entryByNormalized = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);

            foreach (var entry in archive.Entries)
            {
                if (string.IsNullOrEmpty(entry.FullName)
                    || entry.FullName.EndsWith('/')
                    || entry.FullName.EndsWith('\\'))
                {
                    continue;
                }

                if (WebView2ComponentSettings.NormalizeEntryPath(entry.FullName) is not { } normalized)
                {
                    continue;
                }

                if (IsIgnoredEntry(normalized))
                {
                    continue;
                }

                if (!caseInsensitiveLookup.ContainsKey(normalized))
                {
                    caseInsensitiveLookup[normalized] = (entry.FullName, normalized);
                    files.Add(normalized);
                }

                if (!exactLookup.ContainsKey(normalized))
                {
                    exactLookup[normalized] = (entry.FullName, normalized);
                    entryByNormalized[normalized] = entry;
                }
            }

            files.Sort(StringComparer.OrdinalIgnoreCase);

            var singleRootPrefix = DetectSingleTopLevelDirectoryPrefix(files);
            var wallpaperInfo = TryDetectWallpaperEngineProject(
                singleRootPrefix,
                entryByNormalized,
                exactLookup,
                caseInsensitiveLookup);

            var defaultEntry = wallpaperInfo?.EntryFile
                ?? FindDefaultHtmlEntry(singleRootPrefix, files, caseInsensitiveLookup);

            var rootNodes = BuildTree(files);
            return new WebPackageInspectionResult(
                files,
                exactLookup,
                caseInsensitiveLookup,
                rootNodes,
                wallpaperInfo,
                defaultEntry);
        }
    }

    public static bool IsHtmlFile(string path)
    {
        var ext = Path.GetExtension(path);
        return ext.Equals(".html", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".htm", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsIgnoredEntry(string normalizedPath)
    {
        var segments = normalizedPath.Split('/');
        if (segments[0].Equals("__MACOSX", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return segments[^1].Equals(".DS_Store", StringComparison.OrdinalIgnoreCase);
    }

    private static string? DetectSingleTopLevelDirectoryPrefix(List<string> files)
    {
        if (files.Count == 0)
        {
            return null;
        }

        string? commonRoot = null;
        foreach (var file in files)
        {
            var slash = file.IndexOf('/');
            if (slash <= 0)
            {
                return null;
            }

            var root = file[..slash];
            if (commonRoot == null)
            {
                commonRoot = root;
            }
            else if (!commonRoot.Equals(root, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
        }

        return commonRoot + "/";
    }

    private static WallpaperEngineProjectInfo? TryDetectWallpaperEngineProject(
        string? singleRootPrefix,
        Dictionary<string, ZipArchiveEntry> entryByNormalized,
        Dictionary<string, (string EntryFullName, string NormalizedPath)> exactLookup,
        Dictionary<string, (string EntryFullName, string NormalizedPath)> caseInsensitiveLookup)
    {
        var candidates = singleRootPrefix != null
            ? new[] { "project.json", singleRootPrefix + "project.json" }
            : new[] { "project.json" };

        foreach (var candidate in candidates)
        {
            if (!caseInsensitiveLookup.TryGetValue(candidate, out var resolved)
                || !entryByNormalized.TryGetValue(resolved.NormalizedPath, out var entry))
            {
                continue;
            }

            var info = TryParseWallpaperEngineProject(entry, resolved.NormalizedPath, exactLookup, caseInsensitiveLookup);
            if (info != null)
            {
                return info;
            }
        }

        return null;
    }

    private static WallpaperEngineProjectInfo? TryParseWallpaperEngineProject(
        ZipArchiveEntry projectEntry,
        string projectJsonPath,
        Dictionary<string, (string EntryFullName, string NormalizedPath)> exactLookup,
        Dictionary<string, (string EntryFullName, string NormalizedPath)> caseInsensitiveLookup)
    {
        try
        {
            using var entryStream = projectEntry.Open();
            using var buffer = new MemoryStream();
            var chunk = new byte[8192];
            var total = 0;
            int read;
            while ((read = entryStream.Read(chunk, 0, chunk.Length)) > 0)
            {
                total += read;
                if (total > MaxProjectJsonBytes)
                {
                    return null;
                }

                buffer.Write(chunk, 0, read);
            }

            var text = Encoding.UTF8.GetString(buffer.ToArray()).TrimStart('\uFEFF');
            using var document = JsonDocument.Parse(text, ProjectJsonOptions);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (!TryGetStringPropertyIgnoreCase(root, "type", out var projectType)
                || !string.Equals(projectType?.Trim(), "web", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            if (!TryGetStringPropertyIgnoreCase(root, "file", out var rawFile)
                || string.IsNullOrWhiteSpace(rawFile))
            {
                return null;
            }

            var baseDirectory = GetParentDirectory(projectJsonPath);
            var combinedFile = ResolveRelativePath(baseDirectory, rawFile);
            if (combinedFile == null)
            {
                return null;
            }

            string resolvedEntryPath;
            if (exactLookup.TryGetValue(combinedFile, out var exact))
            {
                resolvedEntryPath = exact.NormalizedPath;
            }
            else if (caseInsensitiveLookup.TryGetValue(combinedFile, out var insensitive))
            {
                resolvedEntryPath = insensitive.NormalizedPath;
            }
            else
            {
                return null;
            }

            TryGetStringPropertyIgnoreCase(root, "title", out var title);
            var defaultPropertiesJson = ExtractDefaultPropertiesJson(root);
            var supportsAudio = ExtractSupportsAudioProcessing(root);
            var properties = ExtractPropertyDefinitions(root);
            var localizations = ExtractLocalizations(root);
            return new WallpaperEngineProjectInfo(
                title,
                projectJsonPath,
                resolvedEntryPath,
                defaultPropertiesJson,
                supportsAudio,
                properties,
                localizations);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static bool ExtractSupportsAudioProcessing(JsonElement root)
    {
        if (TryGetPropertyIgnoreCase(root, "general", out var general)
            && general.ValueKind == JsonValueKind.Object
            && TryGetPropertyIgnoreCase(general, "supportsaudioprocessing", out var flag))
        {
            return flag.ValueKind == JsonValueKind.True;
        }

        return false;
    }

    private static IReadOnlyList<WallpaperEnginePropertyDefinition> ExtractPropertyDefinitions(JsonElement root)
    {
        if (!TryGetPropertyIgnoreCase(root, "general", out var general)
            || general.ValueKind != JsonValueKind.Object
            || !TryGetPropertyIgnoreCase(general, "properties", out var properties)
            || properties.ValueKind != JsonValueKind.Object)
        {
            return [];
        }

        var list = new List<WallpaperEnginePropertyDefinition>();
        var declarationIndex = 0;
        foreach (var property in properties.EnumerateObject())
        {
            if (property.Value.ValueKind != JsonValueKind.Object)
            {
                declarationIndex++;
                continue;
            }

            var obj = property.Value;
            TryGetStringPropertyIgnoreCase(obj, "type", out var rawType);
            var normalizedType = rawType?.Trim() ?? string.Empty;
            var hasValue = TryGetPropertyIgnoreCase(obj, "value", out var valueElement);
            var kind = ParsePropertyKind(normalizedType, hasValue);

            TryGetStringPropertyIgnoreCase(obj, "text", out var text);
            TryGetStringPropertyIgnoreCase(obj, "condition", out var condition);
            TryGetIntPropertyIgnoreCase(obj, "order", out var order);
            TryGetIntPropertyIgnoreCase(obj, "index", out var index);
            TryGetDoublePropertyIgnoreCase(obj, "min", out var min);
            TryGetDoublePropertyIgnoreCase(obj, "max", out var max);
            TryGetBoolPropertyIgnoreCase(obj, "fraction", out var fraction);
            TryGetIntPropertyIgnoreCase(obj, "precision", out var precision);
            TryGetDoublePropertyIgnoreCase(obj, "step", out var step);
            TryGetBoolPropertyIgnoreCase(obj, "editable", out var editable);
            TryGetStringPropertyIgnoreCase(obj, "fileType", out var fileType);
            TryGetStringPropertyIgnoreCase(obj, "mode", out var directoryMode);
            TryGetStringPropertyIgnoreCase(obj, "style", out var style);
            TryGetStringPropertyIgnoreCase(obj, "image", out var imagePath);

            var options = ExtractComboOptions(obj);

            list.Add(new WallpaperEnginePropertyDefinition(
                property.Name,
                kind,
                normalizedType,
                text,
                condition,
                order,
                index,
                declarationIndex,
                hasValue ? valueElement.Clone() : null,
                min,
                max,
                fraction,
                precision,
                step,
                editable,
                fileType,
                directoryMode,
                style,
                imagePath,
                options,
                obj.GetRawText()));
            declarationIndex++;
        }

        list.Sort((a, b) =>
        {
            var orderCompare = (a.Order ?? int.MaxValue).CompareTo(b.Order ?? int.MaxValue);
            if (orderCompare != 0)
            {
                return orderCompare;
            }

            var indexCompare = (a.Index ?? int.MaxValue).CompareTo(b.Index ?? int.MaxValue);
            if (indexCompare != 0)
            {
                return indexCompare;
            }

            return a.DeclarationIndex.CompareTo(b.DeclarationIndex);
        });

        return list;
    }

    private static WallpaperEnginePropertyKind ParsePropertyKind(string rawType, bool hasValue) =>
        rawType.ToLowerInvariant() switch
        {
            "bool" => WallpaperEnginePropertyKind.Bool,
            "slider" => WallpaperEnginePropertyKind.Slider,
            "color" => WallpaperEnginePropertyKind.Color,
            "combo" => WallpaperEnginePropertyKind.Combo,
            "textinput" => WallpaperEnginePropertyKind.TextInput,
            "file" => WallpaperEnginePropertyKind.File,
            "directory" => WallpaperEnginePropertyKind.Directory,
            "group" => WallpaperEnginePropertyKind.Group,
            "groupend" => WallpaperEnginePropertyKind.GroupEnd,
            "title" => WallpaperEnginePropertyKind.Title,
            "text" => WallpaperEnginePropertyKind.Text,
            "divider" => WallpaperEnginePropertyKind.Divider,
            "image" => WallpaperEnginePropertyKind.Image,
            _ when hasValue => WallpaperEnginePropertyKind.TextInput,
            _ => WallpaperEnginePropertyKind.Unknown
        };

    private static IReadOnlyList<WallpaperEngineComboOptionDefinition> ExtractComboOptions(JsonElement obj)
    {
        if (!TryGetPropertyIgnoreCase(obj, "options", out var optionsElement)
            || optionsElement.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var list = new List<WallpaperEngineComboOptionDefinition>();
        foreach (var item in optionsElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            if (!TryGetPropertyIgnoreCase(item, "value", out var valueElement))
            {
                continue;
            }

            var valueString = valueElement.ValueKind == JsonValueKind.String
                ? valueElement.GetString() ?? string.Empty
                : valueElement.GetRawText();
            TryGetStringPropertyIgnoreCase(item, "label", out var label);
            list.Add(new WallpaperEngineComboOptionDefinition(
                string.IsNullOrEmpty(label) ? valueString : label,
                valueString,
                valueElement.Clone()));
        }

        return list;
    }

    private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> ExtractLocalizations(JsonElement root)
    {
        JsonElement localizationElement = default;
        var found = TryGetPropertyIgnoreCase(root, "general", out var general)
            && general.ValueKind == JsonValueKind.Object
            && TryGetPropertyIgnoreCase(general, "localization", out localizationElement)
            && localizationElement.ValueKind == JsonValueKind.Object;

        if (!found)
        {
            found = TryGetPropertyIgnoreCase(root, "localization", out localizationElement)
                && localizationElement.ValueKind == JsonValueKind.Object;
        }

        if (!found)
        {
            return new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        }

        var result = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var langEntry in localizationElement.EnumerateObject())
        {
            if (langEntry.Value.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var tokens = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var tokenEntry in langEntry.Value.EnumerateObject())
            {
                if (tokenEntry.Value.ValueKind == JsonValueKind.String)
                {
                    tokens[tokenEntry.Name] = tokenEntry.Value.GetString() ?? string.Empty;
                }
            }

            result[langEntry.Name.Replace('_', '-').ToLowerInvariant()] = tokens;
        }

        return result;
    }

    private static bool TryGetIntPropertyIgnoreCase(JsonElement obj, string name, out int? value)
    {
        if (TryGetPropertyIgnoreCase(obj, name, out var element))
        {
            if (element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out var intVal))
            {
                value = intVal;
                return true;
            }

            if (element.ValueKind == JsonValueKind.String
                && int.TryParse(element.GetString(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var parsed))
            {
                value = parsed;
                return true;
            }
        }

        value = null;
        return false;
    }

    private static bool TryGetDoublePropertyIgnoreCase(JsonElement obj, string name, out double? value)
    {
        if (TryGetPropertyIgnoreCase(obj, name, out var element))
        {
            if (element.ValueKind == JsonValueKind.Number && element.TryGetDouble(out var doubleVal) && double.IsFinite(doubleVal))
            {
                value = doubleVal;
                return true;
            }

            if (element.ValueKind == JsonValueKind.String
                && double.TryParse(element.GetString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsed)
                && double.IsFinite(parsed))
            {
                value = parsed;
                return true;
            }
        }

        value = null;
        return false;
    }

    private static bool TryGetBoolPropertyIgnoreCase(JsonElement obj, string name, out bool? value)
    {
        if (TryGetPropertyIgnoreCase(obj, name, out var element))
        {
            if (element.ValueKind == JsonValueKind.True)
            {
                value = true;
                return true;
            }

            if (element.ValueKind == JsonValueKind.False)
            {
                value = false;
                return true;
            }
        }

        value = null;
        return false;
    }

    private static string ExtractDefaultPropertiesJson(JsonElement root)
    {
        var result = new JsonObject();
        if (TryGetPropertyIgnoreCase(root, "general", out var general)
            && general.ValueKind == JsonValueKind.Object
            && TryGetPropertyIgnoreCase(general, "properties", out var properties)
            && properties.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in properties.EnumerateObject())
            {
                if (property.Value.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                if (TryGetPropertyIgnoreCase(property.Value, "value", out var valueElement))
                {
                    var propNode = new JsonObject
                    {
                        ["value"] = JsonNode.Parse(valueElement.GetRawText())
                    };
                    result[property.Name] = propNode;
                }
            }
        }

        return result.ToJsonString();
    }

    private static string? FindDefaultHtmlEntry(
        string? singleRootPrefix,
        List<string> files,
        Dictionary<string, (string EntryFullName, string NormalizedPath)> caseInsensitiveLookup)
    {
        if (caseInsensitiveLookup.TryGetValue("index.html", out var rootIndexHtml))
        {
            return rootIndexHtml.NormalizedPath;
        }

        if (singleRootPrefix != null
            && caseInsensitiveLookup.TryGetValue(singleRootPrefix + "index.html", out var wrappedIndexHtml))
        {
            return wrappedIndexHtml.NormalizedPath;
        }

        if (caseInsensitiveLookup.TryGetValue("index.htm", out var rootIndexHtm))
        {
            return rootIndexHtm.NormalizedPath;
        }

        if (singleRootPrefix != null
            && caseInsensitiveLookup.TryGetValue(singleRootPrefix + "index.htm", out var wrappedIndexHtm))
        {
            return wrappedIndexHtm.NormalizedPath;
        }

        return files
            .Where(IsHtmlFile)
            .OrderBy(path => path.Count(ch => ch == '/'))
            .ThenBy(path => path, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    private static IReadOnlyList<WebPackageTreeNode> BuildTree(List<string> files)
    {
        var roots = new List<WebPackageTreeNode>();
        var folders = new Dictionary<string, WebPackageTreeNode>(StringComparer.OrdinalIgnoreCase);

        foreach (var file in files)
        {
            var segments = file.Split('/');
            WebPackageTreeNode? parent = null;
            var currentPath = string.Empty;

            for (var i = 0; i < segments.Length; i++)
            {
                var segment = segments[i];
                var isLast = i == segments.Length - 1;
                currentPath = i == 0 ? segment : $"{currentPath}/{segment}";

                if (!isLast)
                {
                    if (!folders.TryGetValue(currentPath, out var folderNode))
                    {
                        folderNode = new WebPackageTreeNode(segment, currentPath, isDirectory: true, isHtmlFile: false);
                        folders[currentPath] = folderNode;
                        if (parent == null)
                        {
                            roots.Add(folderNode);
                        }
                        else
                        {
                            parent.Children.Add(folderNode);
                        }
                    }

                    parent = folderNode;
                }
                else
                {
                    var fileNode = new WebPackageTreeNode(segment, currentPath, isDirectory: false, isHtmlFile: IsHtmlFile(currentPath));
                    if (parent == null)
                    {
                        roots.Add(fileNode);
                    }
                    else
                    {
                        parent.Children.Add(fileNode);
                    }
                }
            }
        }

        SortNodes(roots);
        return roots;
    }

    private static void SortNodes(IList<WebPackageTreeNode> nodes)
    {
        var sorted = nodes
            .OrderByDescending(node => node.IsDirectory)
            .ThenBy(node => node.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        nodes.Clear();
        foreach (var node in sorted)
        {
            if (node.Children.Count > 0)
            {
                SortNodes(node.Children);
            }

            nodes.Add(node);
        }
    }

    private static string GetParentDirectory(string normalizedPath)
    {
        var slash = normalizedPath.LastIndexOf('/');
        return slash < 0 ? string.Empty : normalizedPath[..slash];
    }

    private static string? ResolveRelativePath(string baseDirectory, string relativePath)
    {
        var cleaned = relativePath.Trim().Replace('\\', '/');
        if (cleaned.Length == 0 || cleaned.EndsWith('/'))
        {
            return null;
        }

        var segments = new List<string>();
        if (!cleaned.StartsWith('/') && !string.IsNullOrEmpty(baseDirectory))
        {
            segments.AddRange(baseDirectory.Split('/', StringSplitOptions.RemoveEmptyEntries));
        }

        foreach (var segment in cleaned.TrimStart('/').Split('/'))
        {
            if (string.IsNullOrEmpty(segment) || segment == ".")
            {
                continue;
            }

            if (segment == "..")
            {
                if (segments.Count == 0)
                {
                    return null;
                }

                segments.RemoveAt(segments.Count - 1);
                continue;
            }

            if (!WebView2ComponentSettings.IsSafePathSegment(segment))
            {
                return null;
            }

            segments.Add(segment);
        }

        return segments.Count == 0 ? null : string.Join('/', segments);
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.TryGetProperty(name, out value))
        {
            return true;
        }

        foreach (var prop in obj.EnumerateObject())
        {
            if (prop.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static bool TryGetStringPropertyIgnoreCase(JsonElement obj, string name, out string? value)
    {
        if (TryGetPropertyIgnoreCase(obj, name, out var element) && element.ValueKind == JsonValueKind.String)
        {
            value = element.GetString();
            return true;
        }

        value = null;
        return false;
    }
}
