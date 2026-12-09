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

[AutoJsonTypeName("omls.webView2")]
[Bindable]
public partial class WebView2ComponentSettings : ObservableObject, IComponentSettings
{
    internal const string VirtualHostSuffix = ".webview-component";
    internal const string DefaultEntryFile = "index.html";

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
