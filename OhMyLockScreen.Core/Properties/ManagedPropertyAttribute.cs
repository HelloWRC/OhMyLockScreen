namespace OhMyLockScreen.Core.Properties;

/// <summary>为可编辑的 partial 属性生成值存储、描述符和基础值绑定视图。</summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class ManagedPropertyAttribute : Attribute
{
    public object? DefaultValue { get; init; }
    public string? DefaultValueFactory { get; init; }
    public string? Coerce { get; init; }
    public string[] Notify { get; init; } = [];
}
