namespace OhMyLockScreen.Shared.Attributes.Schema;

/// <summary>为模型类型、属性或枚举成员附加面向 JSON Schema 与 MCP 发现的语义说明及约束。</summary>
[AttributeUsage(
    AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Enum | AttributeTargets.Property | AttributeTargets.Field,
    Inherited = true,
    AllowMultiple = false)]
public sealed class SchemaAnnotationAttribute(string? description = null) : Attribute
{
    public string? Description { get; init; } = description;

    public double Minimum { get; init; } = double.NaN;

    public double Maximum { get; init; } = double.NaN;

    public string? Pattern { get; init; }

    public string? Format { get; init; }

    public string? Unit { get; init; }

    public string? Example { get; init; }
}
