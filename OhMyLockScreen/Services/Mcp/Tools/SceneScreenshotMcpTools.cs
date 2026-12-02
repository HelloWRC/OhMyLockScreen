using System.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OhMyLockScreen.Abstractions.Services.Mcp;
using OhMyLockScreen.Models.Mcp;

namespace OhMyLockScreen.Services.Mcp.Tools;

[McpServerToolType]
internal sealed class SceneScreenshotMcpTools
{
    private readonly McpMainApplicationServices _mainServices;

    public SceneScreenshotMcpTools(McpMainApplicationServices mainServices)
    {
        _mainServices = mainServices;
    }

    [McpServerTool(
        Name = "get_screenshot",
        Title = "截取场景渲染截图",
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        OpenWorld = false)]
    [Description("按当前编辑器逻辑分辨率或指定的自定义逻辑分辨率 (width, height) 截取场景真实渲染画面（返回 PNG 图像与尺寸元信息，不写入 Blob 存储）。")]
    public async Task<CallToolResult> GetScreenshotAsync(
        [Description("可选场景 GUID；省略时截取当前编辑器打开的场景（含未落盘实时改动）。")]
        string? sceneId = null,
        [Description("可选自定义逻辑分辨率宽度（DIP，64..5120）；须与 height 成对指定，缺省使用编辑器当前逻辑分辨率。")]
        int? width = null,
        [Description("可选自定义逻辑分辨率高度（DIP，64..5120）；须与 width 成对指定，缺省使用编辑器当前逻辑分辨率。")]
        int? height = null,
        CancellationToken cancellationToken = default)
    {
        Guid? parsedSceneId = null;
        if (!string.IsNullOrWhiteSpace(sceneId))
        {
            if (!Guid.TryParse(sceneId.Trim(), out var id) || id == Guid.Empty)
            {
                return McpToolResultHelper.Error($"无效的场景 ID '{sceneId}'。");
            }

            parsedSceneId = id;
        }

        if (width.HasValue != height.HasValue)
        {
            return McpToolResultHelper.Error("自定义逻辑分辨率必须同时提供 width 与 height。");
        }

        if (width.HasValue && height.HasValue)
        {
            if (width.Value < SceneEditorSessionService.MinScreenshotDimension
                || width.Value > SceneEditorSessionService.MaxScreenshotDimension)
            {
                return McpToolResultHelper.Error(
                    $"width 超出范围（允许 {SceneEditorSessionService.MinScreenshotDimension}..{SceneEditorSessionService.MaxScreenshotDimension}）。");
            }

            if (height.Value < SceneEditorSessionService.MinScreenshotDimension
                || height.Value > SceneEditorSessionService.MaxScreenshotDimension)
            {
                return McpToolResultHelper.Error(
                    $"height 超出范围（允许 {SceneEditorSessionService.MinScreenshotDimension}..{SceneEditorSessionService.MaxScreenshotDimension}）。");
            }
        }

        try
        {
            var session = _mainServices.Services.GetRequiredService<ISceneEditorSessionService>();
            var shot = await session.CaptureScreenshotAsync(parsedSceneId, width, height, cancellationToken)
                .ConfigureAwait(false);
            var metadata = new ScreenshotMetadataToolResult(
                shot.SceneId.ToString("D"),
                shot.LogicalWidth,
                shot.LogicalHeight,
                shot.PixelWidth,
                shot.PixelHeight,
                "image/png",
                shot.PngBytes.Length);

            return new CallToolResult
            {
                IsError = false,
                Content =
                [
                    ImageContentBlock.FromBytes(shot.PngBytes, "image/png"),
                    new TextContentBlock
                    {
                        Text = McpToolResultHelper.SerializeMetadata(metadata)
                    }
                ]
            };
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or KeyNotFoundException)
        {
            return McpToolResultHelper.Error(exception.Message);
        }
    }
}
