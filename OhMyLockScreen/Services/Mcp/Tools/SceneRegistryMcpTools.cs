using System.ComponentModel;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OhMyLockScreen.Models.Mcp;
using OhMyLockScreen.Shared.Abstractions.Models.FeatureHost;
using OhMyLockScreen.Shared.Abstractions.Models.Ruleset;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Abstractions.Services;
using OhMyLockScreen.Shared.Attributes.Serialization;
using OhMyLockScreen.Shared.Helpers.Serialization;
using OhMyLockScreen.Shared.Services.FeatureHost;
using OhMyLockScreen.Shared.Services.Scene;

namespace OhMyLockScreen.Services.Mcp.Tools;

[McpServerToolType]
internal sealed class SceneRegistryMcpTools
{
    private readonly McpMainApplicationServices _mainServices;

    public SceneRegistryMcpTools(McpMainApplicationServices mainServices)
    {
        _mainServices = mainServices;
    }

    [McpServerTool(
        Name = "list_components",
        Title = "列出可用组件",
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        OpenWorld = false)]
    [Description("列出当前已注册的全部组件类型（含内置与插件组件），返回组件 ID、名称、是否容器、设置类型与默认特性信息。")]
    public ComponentListToolResult ListComponents()
    {
        var components = _mainServices.Services.GetRequiredService<ComponentRegistryService>();
        var items = components.Registered.Select(info => new ComponentListItem(
            info.Id,
            info.Name,
            info.Description,
            info.IsComponentContainer,
            info.ClientSettingsType != null,
            info.ClientSettingsType is { } t
                ? AutoJsonPolymorphicRegistrationHelper.GetTypeDiscriminator(typeof(IComponentSettings), t)
                  ?? t.GetCustomAttribute<AutoJsonTypeNameAttribute>()?.Name
                : null,
            info.ClientSettingsType?.Name,
            info.DefaultFeaturesProviderType != null)).ToArray();
        return new ComponentListToolResult(items);
    }

    [McpServerTool(
        Name = "list_features",
        Title = "列出可用特性",
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        OpenWorld = false)]
    [Description("列出当前已注册的全部特性（可附加到场景、图层或组件的样式/布局/可见性能力）；可通过 target 过滤适用节点类型。")]
    public CallToolResult ListFeatures(
        [Description("可选的节点类型过滤：scene、layer 或 component；留空返回全部特性。")]
        string? target = null)
    {
        string? filter = null;
        if (!string.IsNullOrWhiteSpace(target))
        {
            filter = target.Trim().ToLowerInvariant();
            if (filter is not ("scene" or "layer" or "component"))
            {
                return McpToolResultHelper.Error($"无效的 target '{target}'，可选值：scene、layer、component。");
            }
        }

        var features = _mainServices.Services.GetRequiredService<FeatureRegistryService>();
        var items = features.Registered
            .Select(info => new
            {
                Info = info,
                Targets = McpSchemaExporter.ResolveApplicableNodeKinds(info.TargetType)
            })
            .Where(entry => filter == null || entry.Targets.Contains(filter, StringComparer.OrdinalIgnoreCase))
            .Select(entry => new FeatureListItem(
                entry.Info.Id,
                entry.Info.Name,
                entry.Info.Description,
                entry.Info.TargetType.Name,
                entry.Targets,
                entry.Info.ClientSettingsType != null,
                entry.Info.ClientSettingsType is { } t
                    ? AutoJsonPolymorphicRegistrationHelper.GetTypeDiscriminator(typeof(IFeatureSettings), t)
                      ?? t.GetCustomAttribute<AutoJsonTypeNameAttribute>()?.Name
                    : null,
                entry.Info.ClientSettingsType?.Name))
            .ToArray();

        return McpToolResultHelper.JsonResult(new FeatureListToolResult(items));
    }

    [McpServerTool(
        Name = "list_rules",
        Title = "列出可用规则",
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        OpenWorld = false)]
    [Description("列出当前已注册的全部规则集条件规则（供按规则隐藏特性 hideByRules 使用）。")]
    public RuleListToolResult ListRules()
    {
        var rules = _mainServices.Services.GetRequiredService<IRulesetService>();
        var items = rules.Rules.Values
            .OrderBy(rule => rule.Id, StringComparer.Ordinal)
            .Select(info => new RuleListItem(
                info.Id,
                info.Name,
                info.SettingsType != null,
                info.SettingsType is { } t
                    ? AutoJsonPolymorphicRegistrationHelper.GetTypeDiscriminator(typeof(IRuleSettings), t)
                      ?? t.GetCustomAttribute<AutoJsonTypeNameAttribute>()?.Name
                    : null,
                info.SettingsType?.Name))
            .ToArray();
        return new RuleListToolResult(items);
    }
}
