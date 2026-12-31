using System.Collections.Frozen;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace OhMyLockScreen.Core.Properties;

public abstract class ManagedProperty
{
    private sealed class Metadata(Type type)
    {
        public FrozenDictionary<string, ManagedProperty> Properties { get; } = type
            .GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy)
            .Where(field => field.IsInitOnly && typeof(ManagedProperty).IsAssignableFrom(field.FieldType))
            .Select(field => field.GetValue(null))
            .OfType<ManagedProperty>()
            .Where(property => property.OwnerType.IsAssignableFrom(type))
            .Distinct()
            .ToFrozenDictionary(property => property.Name, StringComparer.Ordinal);
    }

    private static readonly ConditionalWeakTable<Type, Metadata> Types = new();

    private protected ManagedProperty(Type ownerType, string name, Type valueType)
    {
        OwnerType = ownerType;
        Name = name;
        ValueType = valueType;
        PropertyInfo = ownerType.GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
            ?? throw new ArgumentException($"找不到属性 {ownerType.FullName}.{name}。", nameof(name));
        Declaration = PropertyInfo.GetCustomAttribute<ManagedPropertyAttribute>()!;
        JsonName = PropertyInfo.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? name;
        AllowsNull = valueType.IsValueType
            ? Nullable.GetUnderlyingType(valueType) != null
            : new NullabilityInfoContext().Create(PropertyInfo).WriteState != NullabilityState.NotNull;
        DependentProperties = Array.AsReadOnly(Declaration.Notify);
        EffectiveChange = new(name, false);
        TemporaryChange = new(name, true);
    }

    public Type OwnerType { get; }
    public string Name { get; }
    public string JsonName { get; }
    internal bool AllowsNull { get; }
    public Type ValueType { get; }
    public PropertyInfo PropertyInfo { get; }
    public ManagedPropertyAttribute Declaration { get; }
    public IReadOnlyList<string> DependentProperties { get; }
    internal ManagedPropertyChangedEventArgs EffectiveChange { get; }
    internal ManagedPropertyChangedEventArgs TemporaryChange { get; }

    public static IReadOnlyDictionary<string, ManagedProperty> GetRegistered(Type type) =>
        Types.GetValue(type, static owner => new Metadata(owner)).Properties;

    public abstract object? GetBaseValue(IManagedObject owner);
    public abstract bool HasTemporaryValue(IManagedObject owner);
    internal abstract void SetTemporaryValue(ITemporaryValueTarget owner, object? value, object? writer = null);
    internal abstract void ClearTemporaryValue(ITemporaryValueTarget owner, object? writer = null);
}

public delegate ref ManagedValue<T> ManagedValueAccessor<T>(IManagedObject owner);

public sealed class ManagedProperty<T>(
    Type ownerType,
    string name,
    ManagedValueAccessor<T> accessor,
    Func<T, T>? coerce = null) : ManagedProperty(ownerType, name, typeof(T))
{
    internal ref ManagedValue<T> GetStorage(IManagedObject owner) => ref accessor(owner);
    internal T Normalize(T value) => coerce == null ? value : coerce(value);

    public override object? GetBaseValue(IManagedObject owner) => accessor(owner).BaseValue;
    public override bool HasTemporaryValue(IManagedObject owner) => accessor(owner).Temporary != null;
    internal override void SetTemporaryValue(ITemporaryValueTarget owner, object? value, object? writer = null) =>
        owner.SetTemporaryValue(this, (T)value!, writer);
    internal override void ClearTemporaryValue(ITemporaryValueTarget owner, object? writer = null) =>
        owner.ClearTemporaryValue(this, writer);
}

// 只有一个覆盖槽。释放驱动器时，不能清掉后来由调试面板或插件写入的值。
internal sealed class TemporaryValue<T>(T value, object? writer)
{
    public T Value = value;
    public object? Writer = writer;
}

/// <summary>每个实例持有独立存储。仅发生覆盖时分配容器，以区分临时 null 与没有覆盖。</summary>
public struct ManagedValue<T>(T initialValue)
{
    internal T BaseValue = initialValue;
    internal TemporaryValue<T>? Temporary;

    public readonly T Value => Temporary == null ? BaseValue : Temporary.Value!;
}
