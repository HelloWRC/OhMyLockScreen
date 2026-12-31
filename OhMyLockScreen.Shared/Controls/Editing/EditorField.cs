using System.Reflection;
using System.Runtime.CompilerServices;
using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Attributes.Editing;
using OhMyLockScreen.Shared.Attributes.Schema;

namespace OhMyLockScreen.Shared.Controls.Editing;

internal sealed class EditorField
{
    private static readonly ConditionalWeakTable<ManagedProperty, EditorField> Fields = new();

    private EditorField(ManagedProperty property)
    {
        Property = property;
        Metadata = property.PropertyInfo.GetCustomAttribute<EditorPropertyAttribute>() ?? new();
        Numeric = property.PropertyInfo.GetCustomAttribute<NumberEditorAttribute>();
        Schema = property.PropertyInfo.GetCustomAttribute<SchemaAnnotationAttribute>();
        Visible = property.PropertyInfo.GetCustomAttribute<EditorVisibleWhenAttribute>();
        Enabled = property.PropertyInfo.GetCustomAttribute<EditorEnabledWhenAttribute>();
    }

    public ManagedProperty Property { get; }
    public EditorPropertyAttribute Metadata { get; }
    public NumberEditorAttribute? Numeric { get; }
    public SchemaAnnotationAttribute? Schema { get; }
    public EditorVisibleWhenAttribute? Visible { get; }
    public EditorEnabledWhenAttribute? Enabled { get; }

    public static EditorField Get(ManagedProperty property) => Fields.GetValue(property, static key => new EditorField(key));

    public bool Matches(IManagedObject source, EditorConditionAttribute? condition)
    {
        if (condition == null) return true;
        return ManagedProperty.GetRegistered(source.GetType()).TryGetValue(condition.Property, out var other)
            && Equals(other.GetBaseValue(source), condition.Value) != condition.NotEqual;
    }

    public static IEnumerable<EditorField> Enumerate(Type type)
    {
        var properties = ManagedProperty.GetRegistered(type);
        var hierarchy = new Stack<Type>();
        for (var current = type; current != null; current = current.BaseType)
        {
            hierarchy.Push(current);
        }

        // 描述符字典没有声明顺序。按基类到派生类读取属性元数据。
        return hierarchy.SelectMany(owner => owner.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Where(info => properties.TryGetValue(info.Name, out var property) && property.OwnerType == info.DeclaringType)
            .Select(info => Get(properties[info.Name]))
            .Where(field => !field.Metadata.Hidden);
    }
}
