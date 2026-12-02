using System.ComponentModel;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization.Metadata;
using OhMyLockScreen.Services.Scripting;
using OhMyLockScreen.Shared.Abstractions.Models.FeatureHost;
using OhMyLockScreen.Shared.Abstractions.Models.Ruleset;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Abstractions.Services;
using OhMyLockScreen.Shared.Attributes.Schema;
using OhMyLockScreen.Shared.Attributes.Serialization;
using OhMyLockScreen.Shared.Controls.Scene;
using OhMyLockScreen.Shared.Helpers.Serialization;
using OhMyLockScreen.Shared.Models.FeatureHost;
using OhMyLockScreen.Shared.Models.Ruleset;
using OhMyLockScreen.Shared.Models.Scene;
using OhMyLockScreen.Shared.Services.FeatureHost;
using OhMyLockScreen.Shared.Services.Scene;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media;

namespace OhMyLockScreen.Services.Mcp;

internal sealed record ExportedComponentSchema(
    string Id,
    string Name,
    string Description,
    bool IsContainer,
    string? SettingsTypeDiscriminator,
    bool HasSettings,
    JsonNode? Schema);

internal sealed record ExportedFeatureSchema(
    string Id,
    string Name,
    string Description,
    string TargetType,
    IReadOnlyList<string> ApplicableNodeKinds,
    string? SettingsTypeDiscriminator,
    bool HasSettings,
    JsonNode? Schema);

internal sealed record ExportedRuleSchema(
    string Id,
    string Name,
    string? SettingsTypeDiscriminator,
    bool HasSettings,
    JsonNode? Schema);

internal sealed record ExportedSceneSchema(
    string Target,
    string ClrType,
    JsonNode Schema);

internal sealed class McpSchemaExporter(
    ComponentRegistryService components,
    FeatureRegistryService features,
    IRulesetService rules)
{
    public ExportedComponentSchema ExportComponentSchema(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        var info = components.Find(id.Trim())
            ?? throw new KeyNotFoundException($"未找到组件 '{id}'，请先调用 list_components 查看可用组件。");

        string? discriminator = null;
        JsonNode? schema = null;
        if (info.ClientSettingsType is { } settingsType)
        {
            discriminator = AutoJsonPolymorphicRegistrationHelper.GetTypeDiscriminator(typeof(IComponentSettings), settingsType)
                ?? settingsType.GetCustomAttribute<AutoJsonTypeNameAttribute>()?.Name;
            schema = ExportTypeSchema(settingsType, discriminator);
        }

        return new ExportedComponentSchema(
            info.Id,
            info.Name,
            info.Description,
            info.IsComponentContainer,
            discriminator,
            info.ClientSettingsType != null,
            schema);
    }

    public ExportedFeatureSchema ExportFeatureSchema(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        var info = features.Find(id.Trim())
            ?? throw new KeyNotFoundException($"未找到特性 '{id}'，请先调用 list_features 查看可用特性。");

        string? discriminator = null;
        JsonNode? schema = null;
        if (info.ClientSettingsType is { } settingsType)
        {
            discriminator = AutoJsonPolymorphicRegistrationHelper.GetTypeDiscriminator(typeof(IFeatureSettings), settingsType)
                ?? settingsType.GetCustomAttribute<AutoJsonTypeNameAttribute>()?.Name;
            schema = ExportTypeSchema(settingsType, discriminator);
        }

        return new ExportedFeatureSchema(
            info.Id,
            info.Name,
            info.Description,
            info.TargetType.Name,
            ResolveApplicableNodeKinds(info.TargetType),
            discriminator,
            info.ClientSettingsType != null,
            schema);
    }

    public ExportedRuleSchema ExportRuleSchema(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (!rules.Rules.TryGetValue(id.Trim(), out var info))
        {
            throw new KeyNotFoundException($"未找到规则 '{id}'，请先调用 list_rules 查看可用规则。");
        }

        string? discriminator = null;
        JsonNode? schema = null;
        if (info.SettingsType is { } settingsType)
        {
            discriminator = AutoJsonPolymorphicRegistrationHelper.GetTypeDiscriminator(typeof(IRuleSettings), settingsType)
                ?? settingsType.GetCustomAttribute<AutoJsonTypeNameAttribute>()?.Name;
            schema = ExportTypeSchema(settingsType, discriminator);
        }

        return new ExportedRuleSchema(
            info.Id,
            info.Name,
            discriminator,
            info.SettingsType != null,
            schema);
    }

    public ExportedSceneSchema ExportSceneSchema(string? target)
    {
        var normalized = string.IsNullOrWhiteSpace(target) ? "scene" : target.Trim();
        var clrType = normalized.ToLowerInvariant() switch
        {
            "scene" => typeof(SceneSettings),
            "layer" => typeof(LayerSettings),
            "component" => typeof(ComponentSettings),
            "feature" => typeof(FeatureInfo),
            "background" => typeof(BackgroundSettings),
            "brush" => typeof(Brush),
            "gridelement" => typeof(GridElement),
            "ruleset" => typeof(Ruleset),
            "rulegroup" => typeof(RuleGroup),
            "rule" => typeof(Rule),
            "thickness" => typeof(Thickness),
            "cornerradius" => typeof(CornerRadius),
            "color" => typeof(Color),
            _ => throw new ArgumentException(
                $"不支持的场景 schema 目标 '{target}'。可选值：scene, layer, component, feature, background, brush, gridElement, ruleset, ruleGroup, rule, thickness, cornerRadius, color。")
        };

        var schema = ExportTypeSchema(clrType, discriminator: null);
        return new ExportedSceneSchema(normalized, clrType.Name, schema);
    }

    internal static IReadOnlyList<string> ResolveApplicableNodeKinds(Type targetType)
    {
        var kinds = new List<string>(3);
        if (targetType.IsAssignableFrom(typeof(ScenePresenter)))
        {
            kinds.Add("scene");
        }

        if (targetType.IsAssignableFrom(typeof(LayerPresenter)))
        {
            kinds.Add("layer");
        }

        if (targetType.IsAssignableFrom(typeof(ComponentPresenter)))
        {
            kinds.Add("component");
        }

        return kinds;
    }

    internal JsonNode ExportTypeSchema(Type type, string? discriminator = null)
    {
        var options = McpJsonOptionsFactory.GetOptions();
        var exporterOptions = new JsonSchemaExporterOptions
        {
            TreatNullObliviousAsNonNullable = true,
            TransformSchemaNode = TransformSchemaNode
        };

        var root = JsonSchemaExporter.GetJsonSchemaAsNode(options, type, exporterOptions);
        if (!string.IsNullOrEmpty(discriminator) && root is JsonObject rootObj)
        {
            rootObj["x-typeDiscriminator"] = discriminator;
        }

        return root;
    }

    private JsonNode TransformSchemaNode(JsonSchemaExporterContext context, JsonNode schema)
    {
        var rawType = context.TypeInfo.Type;
        var underlying = Nullable.GetUnderlyingType(rawType) ?? rawType;
        var allowNull = Nullable.GetUnderlyingType(rawType) != null
            || context.PropertyInfo?.IsGetNullable == true;

        if (typeof(Brush).IsAssignableFrom(underlying))
        {
            schema = BuildBrushSchema(underlying, allowNull);
        }
        else if (underlying == typeof(Color))
        {
            schema = BuildColorSchema(allowNull);
        }
        else if (underlying == typeof(Thickness))
        {
            schema = BuildThicknessSchema(allowNull);
        }
        else if (underlying == typeof(CornerRadius))
        {
            schema = BuildCornerRadiusSchema(allowNull);
        }
        else if (underlying == typeof(Rule))
        {
            schema = BuildRuleSchema(allowNull);
        }
        else if (underlying == typeof(IComponentSettings))
        {
            schema = BuildPolymorphicStubSchema(
                "多态组件设置；具体 $type 与字段请调用 list_components 及 get_schema_component 查询。",
                "list_components / get_schema_component",
                allowNull);
        }
        else if (underlying == typeof(IFeatureSettings))
        {
            schema = BuildPolymorphicStubSchema(
                "多态特性设置；具体 $type 与字段请调用 list_features 及 get_schema_feature 查询。",
                "list_features / get_schema_feature",
                allowNull);
        }
        else if (underlying == typeof(IRuleSettings))
        {
            schema = BuildPolymorphicStubSchema(
                "多态规则设置；具体 $type 与字段请调用 list_rules 及 get_schema_rule 查询。",
                "list_rules / get_schema_rule",
                allowNull);
        }

        if (schema is not JsonObject obj)
        {
            // Replace unconstrained `true` schemas with an explicit object wrapper so annotations can attach.
            if (schema is JsonValue val && val.TryGetValue<bool>(out var b) && b)
            {
                obj = new JsonObject();
                schema = obj;
            }
            else
            {
                return schema;
            }
        }

        if (underlying.IsEnum)
        {
            EnrichEnumSchema(obj, underlying);
        }

        ApplyTypeAnnotation(obj, underlying);
        if (context.PropertyInfo is { } propertyInfo)
        {
            ApplyPropertyAnnotation(obj, propertyInfo);
        }

        return obj;
    }

    private static void ApplyTypeAnnotation(JsonObject schema, Type type)
    {
        var annotation = type.GetCustomAttribute<SchemaAnnotationAttribute>(inherit: true);
        var description = annotation?.Description ?? type.GetCustomAttribute<DescriptionAttribute>(inherit: true)?.Description;
        if (!string.IsNullOrWhiteSpace(description) && !schema.ContainsKey("description"))
        {
            schema["description"] = description;
        }

        if (annotation != null)
        {
            ApplyAnnotationConstraints(schema, annotation);
        }
    }

    private static void ApplyPropertyAnnotation(JsonObject schema, JsonPropertyInfo propertyInfo)
    {
        var provider = propertyInfo.AttributeProvider;
        if (provider == null)
        {
            return;
        }

        var annotation = provider.GetCustomAttributes(typeof(SchemaAnnotationAttribute), inherit: true)
            .OfType<SchemaAnnotationAttribute>()
            .FirstOrDefault();
        var description = annotation?.Description
            ?? provider.GetCustomAttributes(typeof(DescriptionAttribute), inherit: true)
                .OfType<DescriptionAttribute>()
                .FirstOrDefault()?.Description;

        if (!string.IsNullOrWhiteSpace(description))
        {
            schema["description"] = description;
        }

        if (annotation != null)
        {
            ApplyAnnotationConstraints(schema, annotation);
        }
    }

    private static void ApplyAnnotationConstraints(JsonObject schema, SchemaAnnotationAttribute annotation)
    {
        if (double.IsFinite(annotation.Minimum))
        {
            schema["minimum"] = annotation.Minimum;
        }

        if (double.IsFinite(annotation.Maximum))
        {
            schema["maximum"] = annotation.Maximum;
        }

        if (!string.IsNullOrWhiteSpace(annotation.Pattern))
        {
            schema["pattern"] = annotation.Pattern;
        }

        if (!string.IsNullOrWhiteSpace(annotation.Format))
        {
            schema["format"] = annotation.Format;
        }

        if (!string.IsNullOrWhiteSpace(annotation.Unit))
        {
            schema["x-unit"] = annotation.Unit;
        }

        if (!string.IsNullOrWhiteSpace(annotation.Example))
        {
            schema["examples"] = new JsonArray(JsonValue.Create(annotation.Example)!);
        }
    }

    private static void EnrichEnumSchema(JsonObject schema, Type enumType)
    {
        var names = Enum.GetNames(enumType);
        var valuesNode = new JsonObject();
        var descriptionsNode = new JsonObject();
        var hasMemberDescription = false;

        foreach (var name in names)
        {
            var value = Enum.Parse(enumType, name);
            valuesNode[name] = Convert.ToInt64(value);

            var field = enumType.GetField(name, BindingFlags.Public | BindingFlags.Static);
            if (field != null)
            {
                var ann = field.GetCustomAttribute<SchemaAnnotationAttribute>();
                var desc = ann?.Description ?? field.GetCustomAttribute<DescriptionAttribute>()?.Description;
                if (!string.IsNullOrWhiteSpace(desc))
                {
                    descriptionsNode[name] = desc;
                    hasMemberDescription = true;
                }
            }
        }

        schema["x-enumValues"] = valuesNode;
        if (hasMemberDescription)
        {
            schema["x-enumDescriptions"] = descriptionsNode;
        }
    }

    private static JsonObject BuildBrushSchema(Type brushType, bool allowNull)
    {
        var variants = new List<JsonObject>();
        if (brushType == typeof(Brush) || brushType == typeof(SolidColorBrush))
        {
            variants.Add(BuildBrushVariant(
                "solid",
                "纯色画刷",
                includeTransform: true,
                new KeyValuePair<string, JsonNode>("Color", BuildColorSchema(allowNull: false))));
        }

        if (brushType == typeof(Brush) || brushType == typeof(LinearGradientBrush))
        {
            variants.Add(BuildBrushVariant(
                "linearGradient",
                "线性渐变画刷",
                includeTransform: true,
                new KeyValuePair<string, JsonNode>("StartPoint", BuildPointSchema("渐变起点")),
                new KeyValuePair<string, JsonNode>("EndPoint", BuildPointSchema("渐变终点")),
                new KeyValuePair<string, JsonNode>("MappingMode", BuildEnumStringSchema<BrushMappingMode>()),
                new KeyValuePair<string, JsonNode>("SpreadMethod", BuildEnumStringSchema<GradientSpreadMethod>()),
                new KeyValuePair<string, JsonNode>("ColorInterpolationMode", BuildEnumStringSchema<ColorInterpolationMode>()),
                new KeyValuePair<string, JsonNode>("GradientStops", BuildGradientStopsSchema())));
        }

        if (brushType == typeof(Brush) || brushType == typeof(Microsoft.UI.Xaml.Media.RadialGradientBrush))
        {
            variants.Add(BuildBrushVariant(
                "radialGradient",
                "径向渐变画刷",
                includeTransform: true,
                new KeyValuePair<string, JsonNode>("Center", BuildPointSchema("渐变中心")),
                new KeyValuePair<string, JsonNode>("GradientOrigin", BuildPointSchema("焦点原点")),
                new KeyValuePair<string, JsonNode>("RadiusX", new JsonObject { ["type"] = "number", ["minimum"] = 0 }),
                new KeyValuePair<string, JsonNode>("RadiusY", new JsonObject { ["type"] = "number", ["minimum"] = 0 }),
                new KeyValuePair<string, JsonNode>("MappingMode", BuildEnumStringSchema<BrushMappingMode>()),
                new KeyValuePair<string, JsonNode>("SpreadMethod", BuildEnumStringSchema<GradientSpreadMethod>()),
                new KeyValuePair<string, JsonNode>("InterpolationSpace", BuildEnumStringSchema<Windows.UI.Composition.CompositionColorSpace>()),
                new KeyValuePair<string, JsonNode>("FallbackColor", BuildColorSchema(allowNull: false)),
                new KeyValuePair<string, JsonNode>("GradientStops", BuildGradientStopsSchema())));
        }

        if (brushType == typeof(Brush) || brushType == typeof(AcrylicBrush))
        {
            variants.Add(BuildBrushVariant(
                "acrylic",
                "亚克力模糊画刷",
                includeTransform: false,
                new KeyValuePair<string, JsonNode>("BackgroundSource", BuildEnumStringSchema<AcrylicBackgroundSource>()),
                new KeyValuePair<string, JsonNode>("TintColor", BuildColorSchema(allowNull: false)),
                new KeyValuePair<string, JsonNode>("TintOpacity", new JsonObject { ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1 }),
                new KeyValuePair<string, JsonNode>("TintLuminosityOpacity", new JsonObject { ["type"] = new JsonArray("number", "null"), ["minimum"] = 0, ["maximum"] = 1 }),
                new KeyValuePair<string, JsonNode>("FallbackColor", BuildColorSchema(allowNull: false)),
                new KeyValuePair<string, JsonNode>("AlwaysUseFallback", new JsonObject { ["type"] = "boolean" }),
                new KeyValuePair<string, JsonNode>("TintTransitionDuration", new JsonObject { ["type"] = "string", ["description"] = "TimeSpan 'c' 格式，例如 00:00:00.5000000" })));
        }

        if (brushType == typeof(Brush) || brushType == typeof(ImageBrush))
        {
            variants.Add(BuildBrushVariant(
                "image",
                "图像画刷（通过 upload_blob 上传资产获取 BlobId）",
                includeTransform: true,
                new KeyValuePair<string, JsonNode>("BlobId", new JsonObject
                {
                    ["type"] = new JsonArray("string", "null"),
                    ["pattern"] = "^[0-9a-f]{64}$",
                    ["description"] = "64 位小写 SHA-256 场景 Blob ID"
                }),
                new KeyValuePair<string, JsonNode>("Stretch", BuildEnumStringSchema<Stretch>()),
                new KeyValuePair<string, JsonNode>("AlignmentX", BuildEnumStringSchema<AlignmentX>()),
                new KeyValuePair<string, JsonNode>("AlignmentY", BuildEnumStringSchema<AlignmentY>())));
        }

        var oneOf = new JsonArray();
        foreach (var variant in variants)
        {
            oneOf.Add(variant);
        }

        if (allowNull)
        {
            oneOf.Add(new JsonObject { ["type"] = "null" });
        }

        return new JsonObject
        {
            ["description"] = "UWP 画刷（支持 solid、linearGradient、radialGradient、acrylic、image；在 run_script 的 patch/createBrush 中也支持传入 #RRGGBB 或 #AARRGGBB 颜色字符串作为纯色画刷简写）。",
            ["oneOf"] = oneOf
        };
    }

    private static JsonObject BuildBrushVariant(
        string discriminator,
        string description,
        bool includeTransform,
        params KeyValuePair<string, JsonNode>[] extraProperties)
    {
        var props = new JsonObject
        {
            ["$type"] = new JsonObject { ["const"] = discriminator },
            ["Opacity"] = new JsonObject { ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1 }
        };

        if (includeTransform)
        {
            props["Transform"] = BuildMatrixTransformSchema();
            props["RelativeTransform"] = BuildMatrixTransformSchema();
        }

        foreach (var (key, node) in extraProperties)
        {
            props[key] = node;
        }

        return new JsonObject
        {
            ["type"] = "object",
            ["description"] = description,
            ["required"] = new JsonArray("$type"),
            ["properties"] = props,
            ["additionalProperties"] = false
        };
    }

    private static JsonObject BuildMatrixTransformSchema() => new()
    {
        ["type"] = new JsonArray("object", "null"),
        ["properties"] = new JsonObject
        {
            ["M11"] = new JsonObject { ["type"] = "number" },
            ["M12"] = new JsonObject { ["type"] = "number" },
            ["M21"] = new JsonObject { ["type"] = "number" },
            ["M22"] = new JsonObject { ["type"] = "number" },
            ["OffsetX"] = new JsonObject { ["type"] = "number" },
            ["OffsetY"] = new JsonObject { ["type"] = "number" }
        },
        ["required"] = new JsonArray("M11", "M12", "M21", "M22", "OffsetX", "OffsetY"),
        ["additionalProperties"] = false
    };

    private static JsonObject BuildPointSchema(string description) => new()
    {
        ["type"] = "object",
        ["description"] = description,
        ["properties"] = new JsonObject
        {
            ["X"] = new JsonObject { ["type"] = "number" },
            ["Y"] = new JsonObject { ["type"] = "number" }
        },
        ["required"] = new JsonArray("X", "Y"),
        ["additionalProperties"] = false
    };

    private static JsonObject BuildGradientStopsSchema() => new()
    {
        ["type"] = "array",
        ["items"] = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["Color"] = BuildColorSchema(allowNull: false),
                ["Offset"] = new JsonObject { ["type"] = "number" }
            },
            ["required"] = new JsonArray("Color", "Offset"),
            ["additionalProperties"] = false
        }
    };

    private static JsonObject BuildEnumStringSchema<TEnum>() where TEnum : struct, Enum
    {
        var enumNames = new JsonArray();
        foreach (var name in Enum.GetNames<TEnum>())
        {
            enumNames.Add(name);
        }

        return new JsonObject
        {
            ["type"] = "string",
            ["enum"] = enumNames
        };
    }

    private static JsonObject BuildColorSchema(bool allowNull) => new()
    {
        ["type"] = allowNull ? new JsonArray("string", "null") : "string",
        ["pattern"] = "^#([0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})$",
        ["description"] = "十六进制颜色字符串，格式为 #RRGGBB 或 #AARRGGBB。"
    };

    private static JsonObject BuildThicknessSchema(bool allowNull) => new()
    {
        ["type"] = allowNull ? new JsonArray("object", "null") : "object",
        ["description"] = "四边厚度（DIP）；在 run_script 的 patch/createThickness 中也可简写为单个数值或 {left, top, right, bottom}。",
        ["x-unit"] = "DIP",
        ["properties"] = new JsonObject
        {
            ["Left"] = new JsonObject { ["type"] = "number" },
            ["Top"] = new JsonObject { ["type"] = "number" },
            ["Right"] = new JsonObject { ["type"] = "number" },
            ["Bottom"] = new JsonObject { ["type"] = "number" }
        },
        ["additionalProperties"] = false
    };

    private static JsonObject BuildCornerRadiusSchema(bool allowNull) => new()
    {
        ["type"] = allowNull ? new JsonArray("object", "null") : "object",
        ["description"] = "四角圆角半径（DIP）；在 run_script 的 patch/createCornerRadius 中也可简写为单个数值或 {topLeft, topRight, bottomRight, bottomLeft}。",
        ["x-unit"] = "DIP",
        ["properties"] = new JsonObject
        {
            ["TopLeft"] = new JsonObject { ["type"] = "number", ["minimum"] = 0 },
            ["TopRight"] = new JsonObject { ["type"] = "number", ["minimum"] = 0 },
            ["BottomRight"] = new JsonObject { ["type"] = "number", ["minimum"] = 0 },
            ["BottomLeft"] = new JsonObject { ["type"] = "number", ["minimum"] = 0 }
        },
        ["additionalProperties"] = false
    };

    private static JsonObject BuildRuleSchema(bool allowNull) => new()
    {
        ["type"] = allowNull ? new JsonArray("object", "null") : "object",
        ["description"] = "单条规则条目，包含规则 ID、取反标记与多态规则设置。",
        ["properties"] = new JsonObject
        {
            ["Id"] = new JsonObject { ["type"] = "string", ["description"] = "规则注册 ID（通过 list_rules 查询）。" },
            ["IsReversed"] = new JsonObject { ["type"] = "boolean", ["description"] = "为 true 时对该单条规则的判定结果执行逻辑非（NOT）取反。" },
            ["Settings"] = BuildPolymorphicStubSchema(
                "多态规则设置；具体字段请调用 list_rules 及 get_schema_rule 查询。",
                "list_rules / get_schema_rule",
                allowNull: true)
        },
        ["additionalProperties"] = false
    };

    private static JsonObject BuildPolymorphicStubSchema(string description, string queryHint, bool allowNull) => new()
    {
        ["type"] = allowNull ? new JsonArray("object", "null") : "object",
        ["description"] = description,
        ["x-queryTool"] = queryHint,
        ["properties"] = new JsonObject
        {
            ["$type"] = new JsonObject { ["type"] = "string", ["description"] = $"多态类型鉴别器（见 {queryHint}）。" }
        },
        ["additionalProperties"] = true
    };
}
