using System.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OhMyLockScreen.Models.Mcp;

namespace OhMyLockScreen.Services.Mcp.Tools;

[McpServerToolType]
internal sealed class SceneSchemaMcpTools
{
    private readonly McpMainApplicationServices _mainServices;

    public SceneSchemaMcpTools(McpMainApplicationServices mainServices)
    {
        _mainServices = mainServices;
    }

    [McpServerTool(
        Name = "get_schema_component",
        Title = "获取组件设置 Schema",
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        OpenWorld = false)]
    [Description("获取指定组件设置类型的 JSON Schema、多态 $type 鉴别器与字段语义约束。")]
    public CallToolResult GetComponentSchema(
        [Description("组件注册 ID，例如 omls.components.text、omls.components.clock（可通过 list_components 查询）。")]
        string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return McpToolResultHelper.Error("组件 ID 不能为空。");
        }

        try
        {
            var exporter = _mainServices.Services.GetRequiredService<McpSchemaExporter>();
            return McpToolResultHelper.JsonResult(exporter.ExportComponentSchema(id));
        }
        catch (KeyNotFoundException exception)
        {
            return McpToolResultHelper.Error(exception.Message);
        }
    }

    [McpServerTool(
        Name = "get_schema_feature",
        Title = "获取特性设置 Schema",
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        OpenWorld = false)]
    [Description("获取指定特性设置类型的 JSON Schema、适用目标类型、$type 鉴别器与字段语义约束。")]
    public CallToolResult GetFeatureSchema(
        [Description("特性注册 ID，例如 omls.features.layout.layout、omls.features.appearance.shadow（可通过 list_features 查询）。")]
        string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return McpToolResultHelper.Error("特性 ID 不能为空。");
        }

        try
        {
            var exporter = _mainServices.Services.GetRequiredService<McpSchemaExporter>();
            return McpToolResultHelper.JsonResult(exporter.ExportFeatureSchema(id));
        }
        catch (KeyNotFoundException exception)
        {
            return McpToolResultHelper.Error(exception.Message);
        }
    }

    [McpServerTool(
        Name = "get_schema_rule",
        Title = "获取规则设置 Schema",
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        OpenWorld = false)]
    [Description("获取指定规则集规则设置类型的 JSON Schema 与字段语义约束；无参数规则会返回 hasSettings: false。")]
    public CallToolResult GetRuleSchema(
        [Description("规则注册 ID，例如 classisland.weather.currentWeather、omls.media.field（可通过 list_rules 查询）。")]
        string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return McpToolResultHelper.Error("规则 ID 不能为空。");
        }

        try
        {
            var exporter = _mainServices.Services.GetRequiredService<McpSchemaExporter>();
            return McpToolResultHelper.JsonResult(exporter.ExportRuleSchema(id));
        }
        catch (KeyNotFoundException exception)
        {
            return McpToolResultHelper.Error(exception.Message);
        }
    }

    [McpServerTool(
        Name = "get_schema_scene",
        Title = "获取场景与公共结构 Schema",
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        OpenWorld = false)]
    [Description("获取场景树及公共结构类型的 JSON Schema，用于查询 SceneSettings、LayerSettings、Brush、Thickness 等结构。")]
    public CallToolResult GetSceneSchema(
        [Description("目标模型名称，默认 scene；可选：scene, layer, component, feature, background, brush, gridElement, ruleset, ruleGroup, rule, thickness, cornerRadius, color。")]
        string target = "scene")
    {
        try
        {
            var exporter = _mainServices.Services.GetRequiredService<McpSchemaExporter>();
            return McpToolResultHelper.JsonResult(exporter.ExportSceneSchema(target));
        }
        catch (ArgumentException exception)
        {
            return McpToolResultHelper.Error(exception.Message);
        }
    }
}
