using System.Text.Json;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Attributes.Schema;
using OhMyLockScreen.Shared.Attributes.Serialization;
using Windows.UI.Xaml.Data;

namespace OhMyLockScreen.Models.Scene;

public enum WebView2SourceMode
{
    Website = 0,
    LocalPackage = 1
}

public enum WallpaperEngineLifecycleMode
{
    [SchemaAnnotation("以屏幕保护程序模式运行：window.wallpaperGetUtilities().isScreensaver() 返回 true。")]
    Screensaver = 0,

    [SchemaAnnotation("以桌面壁纸模式运行：window.wallpaperGetUtilities().isWallpaper() 返回 true。")]
    Wallpaper = 1
}

public sealed record WallpaperEngineFileAsset(
    [property: SchemaAnnotation("导入至当前场景的 SHA-256 Blob ID。")]
    string BlobId,
    [property: SchemaAnnotation("用户选择文件的原始文件名，用于展示与虚拟路径扩展名识别。")]
    string? FileName);

public sealed class WallpaperEnginePropertyChangedEventArgs(string? propertyKey, bool isReset) : EventArgs
{
    public string? PropertyKey { get; } = propertyKey;

    public bool IsReset { get; } = isReset;
}

[AutoJsonTypeName("omls.webView2")]
[Bindable]
public partial class WebView2ComponentSettings : ObservableObject, IComponentSettings
{
    internal const string VirtualHostSuffix = ".webview-component";
    internal const string VirtualBlobPrefix = "__omls_blob__";
    internal const string DefaultEntryFile = "index.html";
    internal const int DefaultWallpaperEngineFpsLimit = 60;
    internal const int MinWallpaperEngineFpsLimit = 10;
    internal const int MaxWallpaperEngineFpsLimit = 240;

    [ObservableProperty]
    [property: SchemaAnnotation("网页来源模式：Website 加载远程 HTTP(S) 网址，LocalPackage 加载导入场景的本地 ZIP 网页包。")]
    private WebView2SourceMode _sourceMode = WebView2SourceMode.Website;

    [ObservableProperty]
    [property: SchemaAnnotation("目标网页地址；仅接受 http:// 或 https:// 绝对 URI。", Format = "uri")]
    private string _uri = "";

    [ObservableProperty]
    [property: SchemaAnnotation("本地网页 ZIP 资源包在当前场景中的 SHA-256 Blob ID。")]
    private string? _packageBlobId;

    [ObservableProperty]
    [property: SchemaAnnotation("本地网页 ZIP 资源包的原始文件名，仅用于界面展示。")]
    private string? _packageFileName;

    [ObservableProperty]
    [property: SchemaAnnotation("本地网页 ZIP 资源包内的入口文件相对路径（使用 / 分隔），默认为 index.html。")]
    private string _entryFile = DefaultEntryFile;

    [ObservableProperty]
    [property: SchemaAnnotation("默认 false 禁用指针与键盘输入以免阻挡锁屏滑动/点击解锁；开启后仅在全屏预览与锁屏运行态生效，编辑器画布始终屏蔽网页输入。")]
    private bool _allowInteraction;

    [ObservableProperty]
    [property: SchemaAnnotation("向 Wallpaper Engine 网页壁纸报告的运行模式（生命周期），默认为 Screensaver。")]
    private WallpaperEngineLifecycleMode _wallpaperEngineLifecycleMode = WallpaperEngineLifecycleMode.Screensaver;

    private int _wallpaperEngineFpsLimit = DefaultWallpaperEngineFpsLimit;

    [SchemaAnnotation("向 Wallpaper Engine 网页壁纸报告的 FPS 限制（10–240），默认 60。")]
    public int WallpaperEngineFpsLimit
    {
        get => _wallpaperEngineFpsLimit;
        set => SetProperty(ref _wallpaperEngineFpsLimit, NormalizeFpsLimit(value));
    }

    [ObservableProperty]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [property: SchemaAnnotation("向 Wallpaper Engine 网页壁纸报告的语言代码（如 zh-chs、en-us）；为空时跟随系统语言。")]
    private string? _wallpaperEngineLanguage;

    [ObservableProperty]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [property: SchemaAnnotation("Wallpaper Engine 网页壁纸的自定义属性覆盖值映射（键为 project.json 属性键名）。")]
    private Dictionary<string, JsonElement>? _wallpaperEngineProperties;

    [ObservableProperty]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [property: SchemaAnnotation("Wallpaper Engine 网页壁纸的 file 类型属性对应的场景 Blob 资产映射。")]
    private Dictionary<string, WallpaperEngineFileAsset>? _wallpaperEngineFileProperties;

    internal bool IsUpdatingWallpaperEngineProperty { get; private set; }

    public event EventHandler<WallpaperEnginePropertyChangedEventArgs>? WallpaperEnginePropertyUpdated;

    public static int NormalizeFpsLimit(int fps) =>
        Math.Clamp(fps, MinWallpaperEngineFpsLimit, MaxWallpaperEngineFpsLimit);

    public void SetWallpaperEngineProperty(string key, JsonElement value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        var next = WallpaperEngineProperties != null
            ? new Dictionary<string, JsonElement>(WallpaperEngineProperties, StringComparer.Ordinal)
            : new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        next[key] = value.Clone();
        IsUpdatingWallpaperEngineProperty = true;
        try
        {
            WallpaperEngineProperties = next;
        }
        finally
        {
            IsUpdatingWallpaperEngineProperty = false;
        }

        WallpaperEnginePropertyUpdated?.Invoke(this, new WallpaperEnginePropertyChangedEventArgs(key, isReset: false));
    }

    public void RemoveWallpaperEngineProperty(string key)
    {
        if (string.IsNullOrWhiteSpace(key)
            || WallpaperEngineProperties == null
            || !WallpaperEngineProperties.ContainsKey(key))
        {
            return;
        }

        var next = new Dictionary<string, JsonElement>(WallpaperEngineProperties, StringComparer.Ordinal);
        next.Remove(key);
        IsUpdatingWallpaperEngineProperty = true;
        try
        {
            WallpaperEngineProperties = next.Count == 0 ? null : next;
        }
        finally
        {
            IsUpdatingWallpaperEngineProperty = false;
        }

        WallpaperEnginePropertyUpdated?.Invoke(this, new WallpaperEnginePropertyChangedEventArgs(key, isReset: false));
    }

    public void SetWallpaperEngineFileProperty(string key, string? blobId, string? fileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        var normalizedBlobId = string.IsNullOrWhiteSpace(blobId) ? null : blobId.Trim().ToLowerInvariant();
        if (normalizedBlobId == null)
        {
            if (WallpaperEngineFileProperties == null || !WallpaperEngineFileProperties.ContainsKey(key))
            {
                return;
            }

            var reduced = new Dictionary<string, WallpaperEngineFileAsset>(WallpaperEngineFileProperties, StringComparer.Ordinal);
            reduced.Remove(key);
            IsUpdatingWallpaperEngineProperty = true;
            try
            {
                WallpaperEngineFileProperties = reduced.Count == 0 ? null : reduced;
            }
            finally
            {
                IsUpdatingWallpaperEngineProperty = false;
            }

            WallpaperEnginePropertyUpdated?.Invoke(this, new WallpaperEnginePropertyChangedEventArgs(key, isReset: false));
            return;
        }

        var next = WallpaperEngineFileProperties != null
            ? new Dictionary<string, WallpaperEngineFileAsset>(WallpaperEngineFileProperties, StringComparer.Ordinal)
            : new Dictionary<string, WallpaperEngineFileAsset>(StringComparer.Ordinal);
        next[key] = new WallpaperEngineFileAsset(normalizedBlobId, string.IsNullOrWhiteSpace(fileName) ? null : fileName.Trim());
        IsUpdatingWallpaperEngineProperty = true;
        try
        {
            WallpaperEngineFileProperties = next;
        }
        finally
        {
            IsUpdatingWallpaperEngineProperty = false;
        }

        WallpaperEnginePropertyUpdated?.Invoke(this, new WallpaperEnginePropertyChangedEventArgs(key, isReset: false));
    }

    public void ClearWallpaperEngineProperties()
    {
        var hadAny = WallpaperEngineProperties is { Count: > 0 }
            || WallpaperEngineFileProperties is { Count: > 0 };
        IsUpdatingWallpaperEngineProperty = true;
        try
        {
            WallpaperEngineProperties = null;
            WallpaperEngineFileProperties = null;
        }
        finally
        {
            IsUpdatingWallpaperEngineProperty = false;
        }

        if (hadAny)
        {
            WallpaperEnginePropertyUpdated?.Invoke(this, new WallpaperEnginePropertyChangedEventArgs(null, isReset: true));
        }
    }

    internal static string BuildVirtualBlobPropertyValue(string blobId, string? fileName)
    {
        var normalizedBlobId = blobId.Trim().ToLowerInvariant();
        var rawFileName = Path.GetFileName(fileName?.Trim());
        var safeFileName = !string.IsNullOrWhiteSpace(rawFileName) && IsSafePathSegment(rawFileName)
            ? rawFileName
            : "asset.bin";
        return $"{VirtualBlobPrefix}/{normalizedBlobId}/{System.Uri.EscapeDataString(safeFileName)}";
    }

    internal static bool TryParseVirtualBlobPath(string? relativePath, out string blobId, out string fileName)
    {
        blobId = string.Empty;
        fileName = string.Empty;
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return false;
        }

        var segments = relativePath.Split('/');
        if (segments.Length != 3
            || !string.Equals(segments[0], VirtualBlobPrefix, StringComparison.Ordinal)
            || !IsSha256Hex(segments[1])
            || !IsSafePathSegment(segments[2]))
        {
            return false;
        }

        blobId = segments[1].ToLowerInvariant();
        fileName = segments[2];
        return true;
    }

    private static bool IsSha256Hex(string value)
    {
        if (value.Length != 64)
        {
            return false;
        }

        foreach (var ch in value)
        {
            var isHex = ch is (>= '0' and <= '9') or (>= 'a' and <= 'f') or (>= 'A' and <= 'F');
            if (!isHex)
            {
                return false;
            }
        }

        return true;
    }

    internal static System.Uri? ParseAddress(string? address)
    {
        return System.Uri.TryCreate(address?.Trim(), UriKind.Absolute, out var uri)
            && !string.IsNullOrEmpty(uri.Host)
            && (uri.Scheme == System.Uri.UriSchemeHttp || uri.Scheme == System.Uri.UriSchemeHttps)
            ? uri
            : null;
    }

    internal static string BuildVirtualHost(Guid componentNodeId) =>
        $"{componentNodeId:N}{VirtualHostSuffix}";

    internal static bool IsVirtualHost(System.Uri? uri, Guid componentNodeId) =>
        uri != null
        && componentNodeId != Guid.Empty
        && uri.IsAbsoluteUri
        && uri.Scheme == System.Uri.UriSchemeHttps
        && uri.IsDefaultPort
        && string.Equals(uri.Host, BuildVirtualHost(componentNodeId), StringComparison.OrdinalIgnoreCase);

    internal static string? NormalizeEntryPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var normalized = path.Trim().Replace('\\', '/');
        while (normalized.StartsWith("./", StringComparison.Ordinal))
        {
            normalized = normalized[2..];
        }

        normalized = normalized.TrimStart('/');
        if (normalized.Length == 0 || normalized.EndsWith('/'))
        {
            return null;
        }

        var segments = normalized.Split('/');
        foreach (var segment in segments)
        {
            if (!IsSafePathSegment(segment))
            {
                return null;
            }
        }

        return string.Join('/', segments);
    }

    internal static System.Uri? BuildLocalPackageEntryUri(Guid componentNodeId, string? entryFile)
    {
        if (componentNodeId == Guid.Empty || NormalizeEntryPath(entryFile) is not { } normalized)
        {
            return null;
        }

        var encodedPath = string.Join('/', normalized.Split('/').Select(System.Uri.EscapeDataString));
        return new System.Uri($"https://{BuildVirtualHost(componentNodeId)}/{encodedPath}", UriKind.Absolute);
    }

    internal static string? TryExtractVirtualEntryPath(System.Uri? uri, Guid componentNodeId)
    {
        if (!IsVirtualHost(uri, componentNodeId))
        {
            return null;
        }

        // 检查原始 URI 路径而非已被 Uri 折叠的 AbsolutePath，防止 %2e%2e 等编码路径穿越被静默规范化。
        var rawPath = ExtractRawPathFromOriginalString(uri!) ?? uri!.AbsolutePath;
        rawPath = rawPath.TrimStart('/');
        if (rawPath.Length == 0)
        {
            return string.Empty;
        }

        var rawSegments = rawPath.Split('/');
        var decodedSegments = new string[rawSegments.Length];
        for (var i = 0; i < rawSegments.Length; i++)
        {
            var decoded = System.Uri.UnescapeDataString(rawSegments[i]);
            if (decoded.Contains('/') || decoded.Contains('\\') || !IsSafePathSegment(decoded))
            {
                return null;
            }

            decodedSegments[i] = decoded;
        }

        return string.Join('/', decodedSegments);
    }

    private static string? ExtractRawPathFromOriginalString(System.Uri uri)
    {
        var original = uri.OriginalString;
        if (string.IsNullOrEmpty(original))
        {
            return null;
        }

        var schemeSep = original.IndexOf("://", StringComparison.Ordinal);
        if (schemeSep < 0)
        {
            return null;
        }

        var pathStart = original.IndexOf('/', schemeSep + 3);
        if (pathStart < 0)
        {
            return string.Empty;
        }

        var end = original.IndexOfAny(['?', '#'], pathStart);
        return end < 0 ? original[pathStart..] : original[pathStart..end];
    }

    internal static string FormatLocalDisplayHost(string? packageFileName)
    {
        return string.IsNullOrWhiteSpace(packageFileName)
            ? "本地网页"
            : $"本地网页（{packageFileName.Trim()}）";
    }

    internal static bool IsSafePathSegment(string segment) =>
        !string.IsNullOrEmpty(segment)
        && segment is not "." and not ".."
        && !segment.Contains('\0')
        && segment.IndexOf(':') < 0
        && segment.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
}
