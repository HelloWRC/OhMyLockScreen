using System.Text.Json;
using System.Text.Json.Serialization;
using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Attributes.Editing;
using OhMyLockScreen.Shared.Models;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Attributes.Schema;
using OhMyLockScreen.Core.Attributes.Serialization;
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
public partial class WebView2ComponentSettings : ManagedObject, IComponentSettings
{
    internal const string VirtualHostSuffix = ".webview-component";
    internal const string VirtualBlobPrefix = "__omls_blob__";
    internal const string DefaultEntryFile = "index.html";
    internal const int DefaultWallpaperEngineFpsLimit = 60;
    internal const int MinWallpaperEngineFpsLimit = 10;
    internal const int MaxWallpaperEngineFpsLimit = 240;

    [ManagedProperty(DefaultValue = WebView2SourceMode.Website)]
    [SchemaAnnotation("网页来源模式：Website 加载远程 HTTP(S) 网址，LocalPackage 加载导入场景的本地 ZIP 网页包。")]
    public partial WebView2SourceMode SourceMode { get; set; }

    [ManagedProperty(DefaultValue = "")]
    [SchemaAnnotation("目标网页地址；仅接受 http:// 或 https:// 绝对 URI。", Format = "uri")]
    [EditorProperty("网页地址", Description = "输入完整的网页地址，离开输入框后应用。")]
    public partial string Uri { get; set; }

    [ManagedProperty]
    [SchemaAnnotation("本地网页 ZIP 资源包在当前场景中的 SHA-256 Blob ID。")]
    [EditorProperty(Hidden = true)]
    public partial string? PackageBlobId { get; set; }

    [ManagedProperty]
    [SchemaAnnotation("本地网页 ZIP 资源包的原始文件名，仅用于界面展示。")]
    [EditorProperty(Hidden = true)]
    public partial string? PackageFileName { get; set; }

    [ManagedProperty(DefaultValue = DefaultEntryFile)]
    [SchemaAnnotation("本地网页 ZIP 资源包内的入口文件相对路径（使用 / 分隔），默认为 index.html。")]
    [EditorProperty(Hidden = true)]
    public partial string EntryFile { get; set; }

    [ManagedProperty]
    [SchemaAnnotation("默认 false 禁用指针与键盘输入以免阻挡锁屏滑动/点击解锁；开启后仅在全屏预览与锁屏运行态生效，编辑器画布始终屏蔽网页输入。")]
    [EditorProperty("允许与页面交互", Description = "允许在全屏预览和锁屏时操作网页，编辑画布始终屏蔽网页输入。")]
    public partial bool AllowInteraction { get; set; }

    [ManagedProperty(DefaultValue = WallpaperEngineLifecycleMode.Screensaver)]
    [SchemaAnnotation("向 Wallpaper Engine 网页壁纸报告的运行模式（生命周期），默认为 Screensaver。")]
    [EditorProperty("报告运行模式", Description = "选择向网页壁纸报告的运行环境。", OptionsProvider = typeof(WallpaperEngineLifecycleModeOptions))]
    public partial WallpaperEngineLifecycleMode WallpaperEngineLifecycleMode { get; set; }

    [ManagedProperty(DefaultValue = DefaultWallpaperEngineFpsLimit, Coerce = nameof(NormalizeFpsLimit))]
    [SchemaAnnotation("向 Wallpaper Engine 网页壁纸报告的 FPS 限制（10–240），默认 60。")]
    [EditorProperty("FPS 限制", Description = "限制网页壁纸的每秒帧数。")]
    [NumberEditor(Minimum = MinWallpaperEngineFpsLimit, Maximum = MaxWallpaperEngineFpsLimit, Step = 5)]
    public partial int WallpaperEngineFpsLimit { get; set; }

    [ManagedProperty]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [SchemaAnnotation("向 Wallpaper Engine 网页壁纸报告的语言代码（如 zh-chs、en-us）；为空时跟随系统语言。")]
    [EditorProperty("壁纸语言", Description = "选择网页壁纸支持的语言。")]
    public partial string? WallpaperEngineLanguage { get; set; }

    [ManagedProperty]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [SchemaAnnotation("Wallpaper Engine 网页壁纸的自定义属性覆盖值映射（键为 project.json 属性键名）。")]
    [EditorProperty(Hidden = true)]
    public partial Dictionary<string, JsonElement>? WallpaperEngineProperties { get; set; }

    [ManagedProperty]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [SchemaAnnotation("Wallpaper Engine 网页壁纸的 file 类型属性对应的场景 Blob 资产映射。")]
    [EditorProperty(Hidden = true)]
    public partial Dictionary<string, WallpaperEngineFileAsset>? WallpaperEngineFileProperties { get; set; }

    internal bool IsUpdatingWallpaperEngineProperty { get; private set; }

    public event EventHandler<WallpaperEnginePropertyChangedEventArgs>? WallpaperEnginePropertyUpdated;

    public static int NormalizeFpsLimit(int fps) =>
        Math.Clamp(fps, MinWallpaperEngineFpsLimit, MaxWallpaperEngineFpsLimit);

    public void SetWallpaperEngineProperty(string key, JsonElement value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var next = CopyOverrides(BaseValues.WallpaperEngineProperties);
        next[key] = value.Clone();
        UpdateOverrides(WallpaperEnginePropertiesProperty, key, next);
    }

    public void RemoveWallpaperEngineProperty(string key)
    {
        var current = BaseValues.WallpaperEngineProperties;
        if (string.IsNullOrWhiteSpace(key) || current == null || !current.ContainsKey(key))
        {
            return;
        }

        var next = CopyOverrides(current);
        next.Remove(key);
        UpdateOverrides(WallpaperEnginePropertiesProperty, key, next);
    }

    public void SetWallpaperEngineFileProperty(string key, string? blobId, string? fileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        var current = BaseValues.WallpaperEngineFileProperties;
        if (string.IsNullOrWhiteSpace(blobId))
        {
            if (current == null || !current.ContainsKey(key))
            {
                return;
            }

            var reduced = CopyOverrides(current);
            reduced.Remove(key);
            UpdateOverrides(WallpaperEngineFilePropertiesProperty, key, reduced);
            return;
        }

        var next = CopyOverrides(current);
        next[key] = new WallpaperEngineFileAsset(
            blobId.Trim().ToLowerInvariant(),
            string.IsNullOrWhiteSpace(fileName) ? null : fileName.Trim());
        UpdateOverrides(WallpaperEngineFilePropertiesProperty, key, next);
    }

    private static Dictionary<string, T> CopyOverrides<T>(Dictionary<string, T>? source) =>
        source == null ? new(StringComparer.Ordinal) : new(source, StringComparer.Ordinal);

    private void UpdateOverrides<T>(
        ManagedProperty<Dictionary<string, T>?> property,
        string key,
        Dictionary<string, T> next)
    {
        IsUpdatingWallpaperEngineProperty = true;
        try
        {
            SetBaseValue(property, next.Count == 0 ? null : next);
        }
        finally
        {
            IsUpdatingWallpaperEngineProperty = false;
        }

        // 渲染端按键推送增量，覆盖期间的编辑只应更新面板和持久化配置。
        if (!HasTemporaryValue(property))
        {
            WallpaperEnginePropertyUpdated?.Invoke(this, new WallpaperEnginePropertyChangedEventArgs(key, isReset: false));
        }
    }

    public void ClearWallpaperEngineProperties()
    {
        var refresh = (!HasTemporaryValue(WallpaperEnginePropertiesProperty) && BaseValues.WallpaperEngineProperties is { Count: > 0 })
            || (!HasTemporaryValue(WallpaperEngineFilePropertiesProperty) && BaseValues.WallpaperEngineFileProperties is { Count: > 0 });
        IsUpdatingWallpaperEngineProperty = true;
        try
        {
            BaseValues.WallpaperEngineProperties = null;
            BaseValues.WallpaperEngineFileProperties = null;
        }
        finally
        {
            IsUpdatingWallpaperEngineProperty = false;
        }

        if (refresh)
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
