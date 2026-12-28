using System.Collections;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Jint;
using Jint.Native;
using Jint.Runtime.Interop;
using OhMyLockScreen.Core.Helpers;
using OhMyLockScreen.Core.Helpers.Serialization;
using OhMyLockScreen.Abstractions.Services.Mcp;
using OhMyLockScreen.Models.Features.Layout;
using OhMyLockScreen.Services.Mcp;
using OhMyLockScreen.Services.Scene;
using OhMyLockScreen.Shared.Abstractions.Models.FeatureHost;
using OhMyLockScreen.Shared.Abstractions.Models.Ruleset;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Abstractions.Services;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using OhMyLockScreen.Core.Attributes.Serialization;
using OhMyLockScreen.Shared.Controls.Scene;
using OhMyLockScreen.Shared.Extensions.Scene;
using OhMyLockScreen.Shared.Models.FeatureHost;
using OhMyLockScreen.Shared.Models.Ruleset;
using OhMyLockScreen.Shared.Models.Scene;
using OhMyLockScreen.Shared.Services.FeatureHost;
using OhMyLockScreen.Shared.Services.Scene;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media;

namespace OhMyLockScreen.Services.Scripting;

public sealed class OmlsScriptApi
{
    private readonly Engine _engine;
    private readonly ISceneEditorSessionService _session;
    private readonly ISceneBlobStorageService _blobs;
    private readonly ComponentRegistryService _components;
    private readonly FeatureRegistryService _features;
    private readonly IRulesetService _rules;
    private readonly FontCatalogService _fonts;
    private readonly ScriptObjectMapper _mapper;
    private readonly IReadOnlyDictionary<string, Type> _registeredTypes;

    internal OmlsScriptApi(
        Engine engine,
        ISceneEditorSessionService session,
        ScriptSceneManager sceneService,
        ISceneBlobStorageService blobs,
        ComponentRegistryService components,
        FeatureRegistryService features,
        IRulesetService rules,
        FontCatalogService fonts,
        ScriptObjectMapper mapper,
        IReadOnlyDictionary<string, Type> registeredTypes)
    {
        _engine = engine;
        _session = session;
        SceneService = sceneService;
        _blobs = blobs;
        _components = components;
        _features = features;
        _rules = rules;
        _fonts = fonts;
        _mapper = mapper;
        _registeredTypes = registeredTypes;
    }

    public SceneSettings? Scene => _session.CurrentScene;

    public INode? Selected => _session.CurrentSelectedNode;

    public ScriptSceneManager SceneService { get; }

    public INode? FindNodeById(object nodeId, INode? root = null)
    {
        var id = ParseNodeId(nodeId);
        var searchRoot = root ?? Scene;
        return searchRoot?.FindNodeById(id);
    }

    public INode? GetParent(object nodeOrId, INode? root = null)
    {
        var searchRoot = root ?? Scene;
        if (searchRoot == null)
        {
            return null;
        }

        var target = ResolveNode(nodeOrId, searchRoot);
        if (ReferenceEquals(target, searchRoot))
        {
            return null;
        }

        return FindParentRecursive(searchRoot, target);
    }

    public INode[] FindNodes(JsValue? filterOrPredicate = null, INode? root = null)
    {
        var searchRoot = root ?? Scene;
        if (searchRoot == null)
        {
            return [];
        }

        IEnumerable<INode> allNodes = EnumerateInclusive(searchRoot);
        if (filterOrPredicate is null || filterOrPredicate.IsUndefined() || filterOrPredicate.IsNull())
        {
            return allNodes.ToArray();
        }

        if (filterOrPredicate.IsCallable())
        {
            var matched = new List<INode>();
            foreach (var node in allNodes)
            {
                var arg = JsValue.FromObject(_engine, node);
                var result = filterOrPredicate.Call(JsValue.Null, arg);
                if (result.IsBoolean() && result.AsBoolean()
                    || (!result.IsBoolean() && !result.IsUndefined() && !result.IsNull() && !string.Equals(result.ToString(), "false", StringComparison.OrdinalIgnoreCase)))
                {
                    matched.Add(node);
                }
            }

            return matched.ToArray();
        }

        var filterNode = ScriptValueSerializer.ToJsonNode(filterOrPredicate, McpJsonOptionsFactory.GetOptions());
        if (filterNode is not JsonObject filter)
        {
            throw new ArgumentException("findNodes 参数必须为过滤对象或断言函数。", nameof(filterOrPredicate));
        }

        var kind = TryReadString(filter, "kind");
        var componentId = TryReadString(filter, "componentId");
        var name = TryReadString(filter, "name");
        var nameContains = TryReadString(filter, "nameContains");
        var featureId = TryReadString(filter, "featureId");
        var isVisible = TryReadBool(filter, "isVisible");
        var isLocked = TryReadBool(filter, "isLocked");

        return allNodes.Where(node => MatchesFilter(node, kind, componentId, name, nameContains, featureId, isVisible, isLocked))
            .ToArray();
    }

    public ScriptTreeNodeSummary? GetTree(INode? root = null)
    {
        var targetRoot = root ?? Scene;
        return targetRoot == null ? null : BuildTreeSummary(targetRoot);
    }

    public bool Select(object nodeOrId)
    {
        var editor = _session.ActiveEditorViewModel
            ?? throw new InvalidOperationException("当前未打开场景编辑器，无法设置选区。");
        var scene = editor.Scene
            ?? throw new InvalidOperationException("当前编辑器没有打开的场景。");

        var node = ResolveNode(nodeOrId, scene);
        editor.Select(node);
        return ReferenceEquals(editor.SelectedModel, node);
    }

    public SceneCanvasResolutionInfo GetCanvasResolution() => _session.GetCurrentLogicalResolution();

    public LayerSettings CreateLayer(JsValue? options = null)
    {
        var layer = new LayerSettings
        {
            Kind = LayoutKind.Grid
        };

        if (options is not null && !options.IsUndefined() && !options.IsNull())
        {
            ApplyLayerOrComponentOptions(layer, options, isComponent: false);
        }

        return layer;
    }

    public LayerSettings AddLayer(JsValue? layerOrOptions = null, int? index = null)
    {
        var scene = RequireOpenScene();
        LayerSettings layer;
        if (layerOrOptions is IObjectWrapper { Target: LayerSettings existingLayer })
        {
            layer = existingLayer;
        }
        else
        {
            layer = CreateLayer(layerOrOptions);
            if (string.IsNullOrWhiteSpace(layer.Name) || layer.Name == "图层")
            {
                var hasExplicitName = layerOrOptions is not null && !layerOrOptions.IsUndefined() && !layerOrOptions.IsNull()
                    && ScriptValueSerializer.ToJsonNode(layerOrOptions, McpJsonOptionsFactory.GetOptions()) is JsonObject obj
                    && HasKeyCaseInsensitive(obj, "name");
                if (!hasExplicitName)
                {
                    layer.Name = $"图层 {scene.Layers.Count + 1}";
                }
            }
        }

        if (!SceneHierarchyEditing.CanAccept(scene, layer))
        {
            throw new InvalidOperationException("无法将该图层添加到当前场景。");
        }

        var insertIndex = index.HasValue ? Math.Clamp(index.Value, 0, scene.Layers.Count) : scene.Layers.Count;
        scene.Layers.Insert(insertIndex, layer);
        _session.ActiveEditorViewModel?.Select(layer);
        return layer;
    }

    public ComponentSettings CreateComponent(string componentId, JsValue? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(componentId);
        var info = _components.Find(componentId.Trim())
            ?? throw new KeyNotFoundException($"未找到组件 '{componentId}'。");

        var component = info.CreateSettings();
        var includeDefaultLayout = true;
        JsonObject? optionObj = null;

        if (options is not null && !options.IsUndefined() && !options.IsNull())
        {
            optionObj = ScriptValueSerializer.ToJsonNode(options, McpJsonOptionsFactory.GetOptions()) as JsonObject
                ?? throw new ArgumentException("options 必须是对象。", nameof(options));

            if (TryGetCaseInsensitive(optionObj, "includeDefaultLayout", out var includeLayoutNode)
                && includeLayoutNode is JsonValue includeVal
                && includeVal.TryGetValue<bool>(out var include))
            {
                includeDefaultLayout = include;
            }
        }

        if (includeDefaultLayout && !component.Features.Any(feature => feature.Id == "omls.features.layout.layout"))
        {
            component.Features.Add(new FeatureInfo
            {
                Id = "omls.features.layout.layout",
                Settings = new LayoutFeatureSettings
                {
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            });
        }

        if (optionObj != null)
        {
            ApplyLayerOrComponentOptions(component, options!, isComponent: true);
        }

        return component;
    }

    public ComponentSettings AddComponent(
        object parentOrId,
        object componentIdOrNode,
        JsValue? options = null,
        int? index = null)
    {
        var parent = ResolveNode(parentOrId, Scene);
        if (parent is not LayerSettings and not ComponentSettings { Settings: IComponentContainerSettings })
        {
            throw new InvalidOperationException(
                $"组件只能添加到图层（LayerSettings）或容器组件（omls.components.container）中，当前父节点类型为 {parent.GetType().Name}。");
        }

        ComponentSettings component = componentIdOrNode switch
        {
            ComponentSettings existing => ApplyOptionalComponentOptions(existing, options),
            string id => CreateComponent(id, options),
            _ => throw new ArgumentException("componentIdOrNode 必须为组件注册 ID 或 ComponentSettings 实例。", nameof(componentIdOrNode))
        };

        if (!SceneHierarchyEditing.CanAccept(parent, component)
            || SceneHierarchyEditing.GetChildren(parent) is not { } children)
        {
            throw new InvalidOperationException("目标父节点无法接受该组件（请检查是否造成循环嵌套）。");
        }

        var insertIndex = index.HasValue ? Math.Clamp(index.Value, 0, children.Count) : children.Count;
        children.Insert(insertIndex, component);
        _session.ActiveEditorViewModel?.Select(component);
        return component;
    }

    public bool MoveNode(object nodeOrId, object targetParentOrId, int? index = null)
    {
        var scene = RequireOpenScene();
        var node = ResolveNode(nodeOrId, scene);
        if (ReferenceEquals(node, scene))
        {
            throw new InvalidOperationException("不能移动场景根节点。");
        }

        var sourceParent = FindParentRecursive(scene, node)
            ?? throw new InvalidOperationException("找不到待移动节点的父节点。");
        var targetParent = ResolveNode(targetParentOrId, scene);
        var targetChildren = SceneHierarchyEditing.GetChildren(targetParent)
            ?? throw new InvalidOperationException($"目标节点 {targetParent.GetType().Name} 不能包含子节点。");

        var requestedIndex = index ?? targetChildren.Count;
        var isSameParent = ReferenceEquals(sourceParent, targetParent);

        if (_session.ActiveEditorViewModel is { } editor
            && editor.FindItem(node) is { } treeItem
            && editor.FindItem(targetParent) is { } targetTreeItem)
        {
            var moveIndex = isSameParent
                ? Math.Clamp(requestedIndex, 0, Math.Max(0, targetChildren.Count - 1))
                : Math.Clamp(requestedIndex, 0, targetChildren.Count);
            return editor.MoveItem(treeItem, targetTreeItem, moveIndex);
        }

        return SceneHierarchyEditing.TryMove(node, sourceParent, targetParent, requestedIndex);
    }

    public bool RemoveNode(object nodeOrId)
    {
        var scene = RequireOpenScene();
        var node = ResolveNode(nodeOrId, scene);
        if (ReferenceEquals(node, scene))
        {
            throw new InvalidOperationException("不能移除场景根节点，如需删除场景请调用 omls.sceneService.delete(sceneId)。");
        }

        var parent = FindParentRecursive(scene, node);
        if (parent == null)
        {
            return false;
        }

        if (_session.ActiveEditorViewModel is { } editor && ReferenceEquals(editor.SelectedModel, node))
        {
            editor.Select(parent);
        }

        return node switch
        {
            LayerSettings layer => scene.Layers.Remove(layer),
            ComponentSettings component => RemoveFromList(SceneHierarchyEditing.GetChildren(parent), component),
            _ => false
        };
    }

    public INode DuplicateNode(object nodeOrId, bool insertAfter = true)
    {
        var scene = RequireOpenScene();
        var node = ResolveNode(nodeOrId, scene);
        if (ReferenceEquals(node, scene))
        {
            throw new InvalidOperationException("不能通过 duplicateNode 复制场景根节点，请调用 omls.sceneService.duplicate(sceneId)。");
        }

        var parent = FindParentRecursive(scene, node)
            ?? throw new InvalidOperationException("找不到待复制节点的父节点。");

        INode copy = node switch
        {
            LayerSettings layer => DuplicateLayer(layer),
            ComponentSettings component => DuplicateComponent(component),
            _ => throw new InvalidOperationException($"不支持复制节点类型 {node.GetType().Name}。")
        };

        if (insertAfter)
        {
            var children = SceneHierarchyEditing.GetChildren(parent)
                ?? throw new InvalidOperationException("父节点不支持子节点集合。");
            var currentIndex = children.IndexOf(node);
            var insertIndex = currentIndex >= 0 ? currentIndex + 1 : children.Count;
            children.Insert(insertIndex, copy);
            _session.ActiveEditorViewModel?.Select(copy);
        }

        return copy;
    }

    public FeatureInfo? GetFeature(object nodeOrId, string featureId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(featureId);
        var container = ResolveFeatureContainer(nodeOrId);
        return container.Features.FirstOrDefault(feature => string.Equals(feature.Id, featureId.Trim(), StringComparison.Ordinal));
    }

    public FeatureInfo SetFeature(
        object nodeOrId,
        string featureId,
        JsValue? settingsPatch = null,
        bool? isEnabled = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(featureId);
        var container = ResolveFeatureContainer(nodeOrId);
        var trimmedId = featureId.Trim();
        var info = _features.Find(trimmedId)
            ?? throw new KeyNotFoundException($"未找到特性 '{featureId}'。");

        var targetPresenterType = container switch
        {
            SceneSettings => typeof(ScenePresenter),
            LayerSettings => typeof(LayerPresenter),
            ComponentSettings => typeof(ComponentPresenter),
            _ => throw new InvalidOperationException($"节点类型 {container.GetType().Name} 不支持特性宿主。")
        };

        if (!info.CanAttach(targetPresenterType, container))
        {
            throw new InvalidOperationException(
                info.RequiresContainer ? $"特性 '{info.Id}' 仅适用于场景、图层和容器组件。" :
                $"特性 '{info.Id}' 仅适用于目标类型 {info.TargetType.Name}，不能应用到 {container.GetType().Name}（{targetPresenterType.Name}）。");
        }

        var jsonOptions = McpJsonOptionsFactory.GetOptions();
        var existing = container.Features.FirstOrDefault(feature => string.Equals(feature.Id, info.Id, StringComparison.Ordinal));
        if (existing != null)
        {
            if (isEnabled.HasValue)
            {
                existing.IsEnabled = isEnabled.Value;
            }

            if (settingsPatch is not null && !settingsPatch.IsUndefined() && !settingsPatch.IsNull())
            {
                if (info.ClientSettingsType == null)
                {
                    throw new InvalidOperationException($"特性 '{info.Id}' 没有可配置设置项。");
                }

                var settingsObj = existing.GetSettingsOrCreate(info.ClientSettingsType);
                _mapper.Patch(settingsObj, settingsPatch, jsonOptions);
            }

            return existing;
        }

        var feature = CreateFeature(info.Id, settingsPatch, isEnabled ?? true);
        container.Features.Add(feature);
        return feature;
    }

    public bool RemoveFeature(object nodeOrId, string featureId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(featureId);
        var container = ResolveFeatureContainer(nodeOrId);
        var existing = container.Features.FirstOrDefault(feature => string.Equals(feature.Id, featureId.Trim(), StringComparison.Ordinal));
        return existing != null && container.Features.Remove(existing);
    }

    public FeatureInfo CreateFeature(string featureId, JsValue? settings = null, bool isEnabled = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(featureId);
        var info = _features.Find(featureId.Trim())
            ?? throw new KeyNotFoundException($"未找到特性 '{featureId}'。");

        var feature = new FeatureInfo
        {
            Id = info.Id,
            IsEnabled = isEnabled
        };

        if (info.ClientSettingsType != null)
        {
            var settingsObj = feature.GetSettingsOrCreate(info.ClientSettingsType);
            if (settings is not null && !settings.IsUndefined() && !settings.IsNull())
            {
                _mapper.Patch(settingsObj, settings, McpJsonOptionsFactory.GetOptions());
            }
        }
        else if (settings is not null && !settings.IsUndefined() && !settings.IsNull())
        {
            throw new InvalidOperationException($"特性 '{info.Id}' 没有可配置设置项。");
        }

        return feature;
    }

    public Rule CreateRule(string ruleId, JsValue? settings = null, bool isReversed = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ruleId);
        if (!_rules.Rules.TryGetValue(ruleId.Trim(), out var info))
        {
            throw new KeyNotFoundException($"未找到规则 '{ruleId}'。");
        }

        var rule = new Rule
        {
            Id = info.Id,
            IsReversed = isReversed
        };

        if (info.SettingsType != null)
        {
            var settingsObj = rule.GetSettingsOrCreate(info.SettingsType);
            if (settings is not null && !settings.IsUndefined() && !settings.IsNull())
            {
                _mapper.Patch(settingsObj, settings, McpJsonOptionsFactory.GetOptions());
            }
        }
        else if (settings is not null && !settings.IsUndefined() && !settings.IsNull())
        {
            throw new InvalidOperationException($"规则 '{info.Id}' 没有可配置设置项。");
        }

        return rule;
    }

    public object Patch(object target, JsValue values)
    {
        ArgumentNullException.ThrowIfNull(target);
        return _mapper.Patch(target, values, McpJsonOptionsFactory.GetOptions());
    }

    public object? FromJson(JsValue jsonOrObject, string? typeName = null) =>
        _mapper.FromJson(jsonOrObject, typeName, _registeredTypes, McpJsonOptionsFactory.GetOptions());

    public string ToJson(JsValue? value, bool indented = false)
    {
        var options = McpJsonOptionsFactory.GetOptions(indented);
        var node = ScriptValueSerializer.ToJsonNode(value, options);
        return node is null ? "null" : node.ToJsonString(options);
    }

    public Brush? CreateBrush(JsValue spec) => _mapper.CreateBrush(spec, McpJsonOptionsFactory.GetOptions());

    public Color CreateColor(JsValue hexOrR, int? g = null, int? b = null, int? a = null)
    {
        if (g.HasValue || b.HasValue || a.HasValue)
        {
            var rVal = hexOrR.IsNumber() ? (int)Math.Round(hexOrR.AsNumber()) : throw new ArgumentException("RGB 模式首参数必须为数字。", nameof(hexOrR));
            return Color.FromArgb(
                (byte)Math.Clamp(a ?? 255, 0, 255),
                (byte)Math.Clamp(rVal, 0, 255),
                (byte)Math.Clamp(g ?? 0, 0, 255),
                (byte)Math.Clamp(b ?? 0, 0, 255));
        }

        var node = ScriptValueSerializer.ToJsonNode(hexOrR, McpJsonOptionsFactory.GetOptions())
            ?? throw new ArgumentException("颜色参数不能为空。", nameof(hexOrR));
        return ScriptObjectMapper.DeserializeColorNode(node, McpJsonOptionsFactory.GetOptions());
    }

    public Thickness CreateThickness(double left, double? top = null, double? right = null, double? bottom = null)
    {
        if (!top.HasValue && !right.HasValue && !bottom.HasValue)
        {
            return new Thickness(left);
        }

        if (top.HasValue && !right.HasValue && !bottom.HasValue)
        {
            return new Thickness(left, top.Value, left, top.Value);
        }

        return new Thickness(left, top ?? 0, right ?? 0, bottom ?? 0);
    }

    public CornerRadius CreateCornerRadius(double topLeft, double? topRight = null, double? bottomRight = null, double? bottomLeft = null)
    {
        if (!topRight.HasValue && !bottomRight.HasValue && !bottomLeft.HasValue)
        {
            return new CornerRadius(topLeft);
        }

        return new CornerRadius(topLeft, topRight ?? 0, bottomRight ?? 0, bottomLeft ?? 0);
    }

    public GridElement CreateGridElement(object? mode = null, double value = 1, double minValue = 0, double maxValue = double.PositiveInfinity)
    {
        var parsedMode = mode switch
        {
            null => GridElementMode.Star,
            GridElementMode m => m,
            string s when Enum.TryParse<GridElementMode>(s, ignoreCase: true, out var parsed) => parsed,
            int or long or double => (GridElementMode)Convert.ToInt32(mode),
            _ => throw new ArgumentException($"无效的 GridElementMode '{mode}'。", nameof(mode))
        };

        return new GridElement
        {
            Mode = parsedMode,
            Value = value,
            MinValue = minValue,
            MaxValue = maxValue
        };
    }

    public TypeReference? ResolveType(string typeName)
    {
        if (string.IsNullOrWhiteSpace(typeName))
        {
            return null;
        }

        var trimmed = typeName.Trim();
        if (_registeredTypes.TryGetValue(trimmed, out var exact))
        {
            return TypeReference.CreateTypeReference(_engine, exact);
        }

        foreach (var (alias, type) in _registeredTypes)
        {
            if (string.Equals(alias, trimmed, StringComparison.OrdinalIgnoreCase)
                || string.Equals(type.Name, trimmed, StringComparison.OrdinalIgnoreCase)
                || string.Equals(type.FullName, trimmed, StringComparison.OrdinalIgnoreCase))
            {
                return TypeReference.CreateTypeReference(_engine, type);
            }
        }

        if (AutoJsonPolymorphicRegistrationHelper.TryResolveAnyPolymorphicType(trimmed, out var polyType) && polyType != null)
        {
            return TypeReference.CreateTypeReference(_engine, polyType);
        }

        return null;
    }

    public ScriptComponentDescriptor[] ListComponents() =>
        _components.Registered.Select(info => new ScriptComponentDescriptor(
            info.Id,
            info.Name,
            info.Description,
            info.IsComponentContainer,
            info.ClientSettingsType is { } t
                ? AutoJsonPolymorphicRegistrationHelper.GetTypeDiscriminator(typeof(IComponentSettings), t)
                  ?? t.GetCustomAttribute<AutoJsonTypeNameAttribute>()?.Name
                : null)).ToArray();

    public ScriptFeatureDescriptor[] ListFeatures(string? target = null)
    {
        var filter = target?.Trim().ToLowerInvariant();
        return _features.Registered
            .Select(info => new
            {
                Info = info,
                Kinds = McpSchemaExporter.ResolveApplicableNodeKinds(info.TargetType)
            })
            .Where(entry => string.IsNullOrEmpty(filter) || entry.Kinds.Contains(filter, StringComparer.OrdinalIgnoreCase))
            .Select(entry => new ScriptFeatureDescriptor(
                entry.Info.Id,
                entry.Info.Name,
                entry.Info.Description,
                entry.Info.TargetType.Name,
                entry.Kinds,
                entry.Info.ClientSettingsType is { } t
                    ? AutoJsonPolymorphicRegistrationHelper.GetTypeDiscriminator(typeof(IFeatureSettings), t)
                      ?? t.GetCustomAttribute<AutoJsonTypeNameAttribute>()?.Name
                    : null))
            .ToArray();
    }

    public ScriptRuleDescriptor[] ListRules() =>
        _rules.Rules.Values.OrderBy(r => r.Id, StringComparer.Ordinal).Select(info => new ScriptRuleDescriptor(
            info.Id,
            info.Name,
            info.SettingsType is { } t
                ? AutoJsonPolymorphicRegistrationHelper.GetTypeDiscriminator(typeof(IRuleSettings), t)
                  ?? t.GetCustomAttribute<AutoJsonTypeNameAttribute>()?.Name
                : null)).ToArray();

    public IReadOnlyList<string> GetFontFamilies() => _fonts.FontFamilies;

    public string? GetBlobUri(string blobId, object? sceneId = null)
    {
        var id = sceneId is null
            ? Scene?.SceneId ?? throw new InvalidOperationException("当前未打开场景，请传入 sceneId。")
            : ScriptSceneManager.ParseSceneId(sceneId, nameof(sceneId));
        return _blobs.GetBlobUri(id, blobId)?.ToString();
    }

    public string NewGuid() => Guid.NewGuid().ToString("D");

    private SceneSettings RequireOpenScene() =>
        Scene ?? throw new InvalidOperationException("当前未打开场景编辑器，请先打开编辑器或调用 omls.sceneService.open(sceneId)。");

    private INode ResolveNode(object nodeOrId, INode? searchRoot)
    {
        if (nodeOrId is INode node)
        {
            return node;
        }

        var root = searchRoot ?? RequireOpenScene();
        var id = ParseNodeId(nodeOrId);
        return root.FindNodeById(id)
            ?? throw new KeyNotFoundException($"在场景中未找到节点 '{id:D}'。");
    }

    private IFeatureContainer ResolveFeatureContainer(object nodeOrId)
    {
        var node = ResolveNode(nodeOrId, Scene);
        return node as IFeatureContainer
            ?? throw new InvalidOperationException($"节点类型 {node.GetType().Name} 不支持特性集合。");
    }

    private ComponentSettings ApplyOptionalComponentOptions(ComponentSettings component, JsValue? options)
    {
        if (options is not null && !options.IsUndefined() && !options.IsNull())
        {
            ApplyLayerOrComponentOptions(component, options, isComponent: true);
        }

        return component;
    }

    private void ApplyLayerOrComponentOptions(INode target, JsValue options, bool isComponent)
    {
        var node = ScriptValueSerializer.ToJsonNode(options, McpJsonOptionsFactory.GetOptions());
        if (node is not JsonObject obj)
        {
            throw new ArgumentException("options 必须是对象。", nameof(options));
        }

        JsonNode? featuresNode = null;
        var patchObj = new JsonObject();
        foreach (var (key, value) in obj)
        {
            if (isComponent && string.Equals(key, "includeDefaultLayout", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (string.Equals(key, "features", StringComparison.OrdinalIgnoreCase))
            {
                featuresNode = value;
                continue;
            }

            patchObj[key] = value?.DeepClone();
        }

        if (patchObj.Count > 0)
        {
            _mapper.PatchObject(target, patchObj, McpJsonOptionsFactory.GetOptions());
        }

        if (featuresNode != null)
        {
            ApplyOptionFeatures(target, featuresNode);
        }
    }

    private void ApplyOptionFeatures(INode target, JsonNode featuresNode)
    {
        if (featuresNode is JsonArray featureArray)
        {
            foreach (var item in featureArray)
            {
                if (item is not JsonObject featObj)
                {
                    throw new ArgumentException("features 数组中的每一项必须是对象。");
                }

                var id = TryReadString(featObj, "id")
                    ?? throw new ArgumentException("features 数组中的对象缺少 'id' 字段。");
                var enabled = TryReadBool(featObj, "isEnabled");
                TryGetCaseInsensitive(featObj, "settings", out var settingsNode);
                ApplyJsonFeature(target, id, settingsNode, enabled);
            }

            return;
        }

        if (featuresNode is JsonObject featureMap)
        {
            foreach (var (featureId, settingsNode) in featureMap)
            {
                ApplyJsonFeature(target, featureId, settingsNode, isEnabled: null);
            }

            return;
        }

        throw new ArgumentException("options.features 必须是特性数组或 { featureId: settings } 对象。");
    }

    private void ApplyJsonFeature(INode target, string featureId, JsonNode? settingsNode, bool? isEnabled)
    {
        var jsSettings = settingsNode is null
            ? JsValue.Undefined
            : JsValue.FromObject(_engine, settingsNode);
        SetFeature(target, featureId, jsSettings, isEnabled);
    }

    private static LayerSettings DuplicateLayer(LayerSettings source)
    {
        var copy = ConfigureFileHelper.CopyObject(source);
        copy.RegenerateNodeIds();
        if (!string.IsNullOrWhiteSpace(copy.Name))
        {
            copy.Name += " 副本";
        }

        return copy;
    }

    private static ComponentSettings DuplicateComponent(ComponentSettings source)
    {
        var copy = ConfigureFileHelper.CopyObject(source);
        copy.RegenerateNodeIds();
        if (!string.IsNullOrWhiteSpace(copy.Name))
        {
            copy.Name += " 副本";
        }

        return copy;
    }

    private static bool RemoveFromList(IList? list, object item)
    {
        if (list == null || !list.Contains(item))
        {
            return false;
        }

        list.Remove(item);
        return true;
    }

    private static Guid ParseNodeId(object? value) => value switch
    {
        INode node => node.NodeId,
        Guid guid when guid != Guid.Empty => guid,
        string str when Guid.TryParse(str.Trim(), out var parsed) && parsed != Guid.Empty => parsed,
        _ => throw new ArgumentException($"无效的节点 ID '{value}'。", nameof(value))
    };

    private static IEnumerable<INode> EnumerateInclusive(INode root)
    {
        yield return root;
        foreach (var descendant in root.EnumerateDescendants())
        {
            yield return descendant;
        }
    }

    private static INode? FindParentRecursive(INode current, INode target)
    {
        foreach (var child in current.EnumerateChildren())
        {
            if (ReferenceEquals(child, target))
            {
                return current;
            }

            var nested = FindParentRecursive(child, target);
            if (nested != null)
            {
                return nested;
            }
        }

        return null;
    }

    private static bool MatchesFilter(
        INode node,
        string? kind,
        string? componentId,
        string? name,
        string? nameContains,
        string? featureId,
        bool? isVisible,
        bool? isLocked)
    {
        var nodeKind = node switch
        {
            SceneSettings => "scene",
            LayerSettings => "layer",
            ComponentSettings => "component",
            _ => node.GetType().Name
        };

        if (!string.IsNullOrEmpty(kind) && !string.Equals(nodeKind, kind, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(componentId)
            && (node is not ComponentSettings comp || !string.Equals(comp.Id, componentId, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        var nodeName = node switch
        {
            SceneSettings s => s.Name,
            LayerSettings l => l.Name,
            ComponentSettings c => c.Name,
            _ => string.Empty
        };

        if (name != null && !string.Equals(nodeName, name, StringComparison.Ordinal))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(nameContains)
            && !nodeName.Contains(nameContains, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(featureId)
            && (node is not IFeatureContainer fc || !fc.Features.Any(f => string.Equals(f.Id, featureId, StringComparison.Ordinal))))
        {
            return false;
        }

        if (isVisible.HasValue)
        {
            var actualVisible = node switch
            {
                LayerSettings l => l.IsVisible,
                ComponentSettings c => c.IsVisible,
                _ => true
            };
            if (actualVisible != isVisible.Value)
            {
                return false;
            }
        }

        if (isLocked.HasValue)
        {
            var actualLocked = node switch
            {
                LayerSettings l => l.IsLocked,
                ComponentSettings c => c.IsLocked,
                _ => false
            };
            if (actualLocked != isLocked.Value)
            {
                return false;
            }
        }

        return true;
    }

    private static ScriptTreeNodeSummary BuildTreeSummary(INode node) => node switch
    {
        SceneSettings scene => new ScriptTreeNodeSummary(
            scene.NodeId.ToString("D"),
            "scene",
            scene.Name,
            null,
            true,
            false,
            scene.Features.Select(f => f.Id).ToArray(),
            scene.Layers.Select(BuildTreeSummary).ToArray()),
        LayerSettings layer => new ScriptTreeNodeSummary(
            layer.NodeId.ToString("D"),
            "layer",
            layer.Name,
            null,
            layer.IsVisible,
            layer.IsLocked,
            layer.Features.Select(f => f.Id).ToArray(),
            layer.Children.Select(BuildTreeSummary).ToArray()),
        ComponentSettings component => new ScriptTreeNodeSummary(
            component.NodeId.ToString("D"),
            "component",
            component.Name,
            component.Id,
            component.IsVisible,
            component.IsLocked,
            component.Features.Select(f => f.Id).ToArray(),
            component.EnumerateChildren().Select(BuildTreeSummary).ToArray()),
        _ => new ScriptTreeNodeSummary(
            node.NodeId.ToString("D"),
            node.GetType().Name,
            string.Empty,
            null,
            true,
            false,
            node is IFeatureContainer container ? container.Features.Select(f => f.Id).ToArray() : [],
            node.EnumerateChildren().Select(BuildTreeSummary).ToArray())
    };

    private static bool TryGetCaseInsensitive(JsonObject obj, string name, out JsonNode? value)
    {
        if (obj.TryGetPropertyValue(name, out value))
        {
            return true;
        }

        foreach (var (key, propValue) in obj)
        {
            if (string.Equals(key, name, StringComparison.OrdinalIgnoreCase))
            {
                value = propValue;
                return true;
            }
        }

        value = null;
        return false;
    }

    private static bool HasKeyCaseInsensitive(JsonObject obj, string name) =>
        TryGetCaseInsensitive(obj, name, out _);

    private static string? TryReadString(JsonObject obj, string name) =>
        TryGetCaseInsensitive(obj, name, out var node) && node is JsonValue val && val.TryGetValue<string>(out var s)
            ? s
            : null;

    private static bool? TryReadBool(JsonObject obj, string name) =>
        TryGetCaseInsensitive(obj, name, out var node) && node is JsonValue val && val.TryGetValue<bool>(out var b)
            ? b
            : null;
}

public sealed record ScriptTreeNodeSummary(
    string NodeId,
    string Kind,
    string Name,
    string? ComponentId,
    bool IsVisible,
    bool IsLocked,
    IReadOnlyList<string> FeatureIds,
    IReadOnlyList<ScriptTreeNodeSummary> Children);

public sealed record ScriptComponentDescriptor(
    string Id,
    string Name,
    string Description,
    bool IsContainer,
    string? SettingsTypeDiscriminator);

public sealed record ScriptFeatureDescriptor(
    string Id,
    string Name,
    string Description,
    string TargetType,
    IReadOnlyList<string> ApplicableNodeKinds,
    string? SettingsTypeDiscriminator);

public sealed record ScriptRuleDescriptor(
    string Id,
    string Name,
    string? SettingsTypeDiscriminator);
