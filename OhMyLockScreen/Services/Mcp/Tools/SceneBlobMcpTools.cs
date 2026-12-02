using System.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OhMyLockScreen.Abstractions.Services.Mcp;
using OhMyLockScreen.Models.Mcp;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;

namespace OhMyLockScreen.Services.Mcp.Tools;

[McpServerToolType]
internal sealed class SceneBlobMcpTools
{
    private const int MaxDecodedBytes = 24 * 1024 * 1024;
    private const int MaxBase64StringLength = 34 * 1024 * 1024;

    private readonly McpMainApplicationServices _mainServices;

    public SceneBlobMcpTools(McpMainApplicationServices mainServices)
    {
        _mainServices = mainServices;
    }

    [McpServerTool(
        Name = "upload_blob",
        Title = "上传场景资产 Blob",
        ReadOnly = false,
        Destructive = false,
        Idempotent = true,
        OpenWorld = false)]
    [Description("将 Base64 编码的文件（图片、视频等，支持纯 Base64 或 data:*;base64,* Data URI）导入指定场景的 Blob 存储并返回 64 位 SHA-256 blobId。")]
    public async Task<CallToolResult> UploadBlobAsync(
        [Description("Base64 编码的文件内容，支持纯 Base64 字符串或 data:<mime>;base64,<payload> 格式。")]
        string contentBase64,
        [Description("可选目标场景 GUID；省略时使用当前场景编辑器打开的场景。")]
        string? sceneId = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(contentBase64))
        {
            return McpToolResultHelper.Error("contentBase64 不能为空。");
        }

        var payload = StripDataUriPrefix(contentBase64.Trim());
        if (payload.Length == 0)
        {
            return McpToolResultHelper.Error("Base64 内容为空。");
        }

        if (payload.Length > MaxBase64StringLength)
        {
            return McpToolResultHelper.Error($"Base64 内容过大，最大允许导入 {MaxDecodedBytes / (1024 * 1024)} MiB 二进制文件。");
        }

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(payload);
        }
        catch (FormatException)
        {
            return McpToolResultHelper.Error("contentBase64 不是有效的 Base64 编码内容。");
        }

        if (bytes.Length == 0)
        {
            return McpToolResultHelper.Error("解码后的文件内容不能为空。");
        }

        if (bytes.Length > MaxDecodedBytes)
        {
            return McpToolResultHelper.Error($"文件内容超出限制（{bytes.Length} 字节 > {MaxDecodedBytes} 字节）。");
        }

        var session = _mainServices.Services.GetRequiredService<ISceneEditorSessionService>();
        Guid targetSceneId;
        if (!string.IsNullOrWhiteSpace(sceneId))
        {
            if (!Guid.TryParse(sceneId.Trim(), out targetSceneId) || targetSceneId == Guid.Empty)
            {
                return McpToolResultHelper.Error($"无效的场景 ID '{sceneId}'。");
            }
        }
        else if (session.CurrentScene is { SceneId: var openId } && openId != Guid.Empty)
        {
            targetSceneId = openId;
        }
        else
        {
            return McpToolResultHelper.Error("当前未打开场景编辑器，请显式提供 sceneId 或先调用 omls.sceneService.open(sceneId)。");
        }

        try
        {
            var blobs = _mainServices.Services.GetRequiredService<ISceneBlobStorageService>();
            await using var stream = new MemoryStream(bytes, writable: false);
            var blobId = await blobs.ImportAsync(targetSceneId, stream, cancellationToken).ConfigureAwait(false);
            var uri = blobs.GetBlobUri(targetSceneId, blobId)?.ToString();

            return McpToolResultHelper.JsonResult(new UploadBlobToolResult(
                blobId,
                targetSceneId.ToString("D"),
                bytes.Length,
                uri));
        }
        catch (KeyNotFoundException)
        {
            return McpToolResultHelper.Error($"场景 '{targetSceneId:D}' 不存在。");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return McpToolResultHelper.Error($"导入 Blob 失败：{exception.Message}");
        }
    }

    private static string StripDataUriPrefix(string input)
    {
        if (!input.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return input;
        }

        var commaIndex = input.IndexOf(',');
        if (commaIndex < 0)
        {
            return input;
        }

        var header = input[..commaIndex];
        return header.Contains(";base64", StringComparison.OrdinalIgnoreCase)
            ? input[(commaIndex + 1)..].Trim()
            : string.Empty;
    }
}
