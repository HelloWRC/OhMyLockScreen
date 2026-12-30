using System.Collections.Frozen;
using System.Reflection;
using System.Runtime.CompilerServices;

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
        DependentProperties = Array.AsReadOnly(Declaration.Notify);
        EffectiveChange = new(name, false);
        TemporaryChange = new(name, true);
    }

    public Type OwnerType { get; }
    public string Name { get; }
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
    internal abstract void SetTemporaryValue(ITemporaryValueTarget owner, object? value);
    internal abstract void ClearTemporaryValue(ITemporaryValueTarget owner);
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
    internal override void SetTemporaryValue(ITemporaryValueTarget owner, object? value) =>
        owner.SetTemporaryValue(this, (T)value!);
    internal override void ClearTemporaryValue(ITemporaryValueTarget owner) => owner.ClearTemporaryValue(this);
}

/// <summary>每个实例持有独立存储。仅发生覆盖时分配容器，以区分临时 null 与没有覆盖。</summary>
public struct ManagedValue<T>(T initialValue)
{
    internal T BaseValue = initialValue;
    internal StrongBox<T>? Temporary;

    public readonly T Value => Temporary == null ? BaseValue : Temporary.Value!;
}
