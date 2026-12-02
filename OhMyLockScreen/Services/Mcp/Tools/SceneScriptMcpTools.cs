using System.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OhMyLockScreen.Models.Mcp;
using OhMyLockScreen.Shared.Abstractions.Services.Scripting;
using OhMyLockScreen.Shared.Models.Scripting;

namespace OhMyLockScreen.Services.Mcp.Tools;

[McpServerToolType]
internal sealed class SceneScriptMcpTools
{
    private const int MinTimeoutMs = 100;
    private const int MaxTimeoutMs = 60_000;
    private const int DefaultTimeoutMs = 10_000;

    private readonly McpMainApplicationServices _mainServices;

    public SceneScriptMcpTools(McpMainApplicationServices mainServices)
    {
        _mainServices = mainServices;
    }

    [McpServerTool(
        Name = "run_script",
        Title = "运行场景编辑脚本",
        ReadOnly = false,
        Destructive = true,
        Idempotent = false,
        OpenWorld = false)]
    [Description(
        "在应用桌面 UI 线程通过 Jint 执行 JavaScript 脚本以读写和编辑场景。使用 `return ...` 返回 JSON 结果（console 输出记录在 logs）。" +
        "全局对象 `omls` 提供：`scene`（当前打开的场景，未打开编辑器时为 null）、`selected`（当前选中节点）、" +
        "`sceneService`（getScenes/load/create/duplicate/delete/setActive/save/open/hasBlob/getBlobUri）、" +
        "查询（findNodeById/getParent/findNodes/getTree/select/getCanvasResolution）、" +
        "树编辑（createLayer/addLayer/createComponent/addComponent/moveNode/removeNode/duplicateNode）、" +
        "特性与规则（getFeature/setFeature/removeFeature/createFeature/createRule）、" +
        "序列化与值构造（patch/fromJson/toJson/createBrush/createColor/createThickness/createCornerRadius/createGridElement/newGuid）、" +
        "以及 `types` / `resolveType` / `listComponents` / `listFeatures` / `listRules` / `getFontFamilies`。")]
    public async Task<CallToolResult> RunScriptAsync(
        [Description("要执行的 JavaScript 代码；支持顶层 return 语句返回结构化结果。")]
        string script,
        [Description("可选执行超时（毫秒），范围 100..60000，默认 10000。")]
        int? timeoutMs = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(script))
        {
            return McpToolResultHelper.Error("script 参数不能为空。");
        }

        var clampedTimeout = Math.Clamp(timeoutMs ?? DefaultTimeoutMs, MinTimeoutMs, MaxTimeoutMs);
        var options = new ScriptExecutionOptions
        {
            Timeout = TimeSpan.FromMilliseconds(clampedTimeout)
        };

        var scriptService = _mainServices.Services.GetRequiredService<IScriptService>();
        var result = await scriptService.ExecuteAsync(script, options, cancellationToken).ConfigureAwait(false);
        return McpToolResultHelper.JsonResult(result, isError: !result.Success);
    }
}
