using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization.Metadata;
using OhMyLockScreen.Core.Attributes.Serialization;
using OhMyLockScreen.Core.Properties;

namespace OhMyLockScreen.Core.Helpers.Serialization;

public static class AutoJsonPolymorphicRegistrationHelper
{
    private static readonly object Sync = new();
    private static int _registrationVersion;

    public static int RegistrationVersion => Volatile.Read(ref _registrationVersion);

    private static HashSet<Type> DiscoveredBaseTypes { get; } = [];

    private static ConcurrentDictionary<Type, ConcurrentDictionary<string, Type>> TypeAlias { get; } = [];

    private static HashSet<Type> GetAllBaseTypes(Type type)
    {
        var result = new HashSet<Type>(type.GetInterfaces());
        var baseType = type.BaseType;
        while (baseType != null)
        {
            result.Add(baseType);
            baseType = baseType.BaseType;
        }

        return result;
    }

    public static DefaultJsonTypeInfoResolver CreateJsonTypeInfoResolver()
    {
        return new DefaultJsonTypeInfoResolver()
        {
            Modifiers = { JsonTypeInfoResolverModifier, UseManagedBaseValues }
        };
    }

    private static void UseManagedBaseValues(JsonTypeInfo info)
    {
        if (info.Kind != JsonTypeInfoKind.Object || !typeof(IManagedObject).IsAssignableFrom(info.Type))
        {
            return;
        }

        var descriptors = ManagedProperty.GetRegistered(info.Type);
        foreach (var property in info.Properties)
        {
            // 按 CLR 成员匹配，保留 JSON 别名、忽略条件及已有转换器。
            if (property.Get != null && property.AttributeProvider is PropertyInfo member &&
                descriptors.TryGetValue(member.Name, out var descriptor))
            {
                property.Get = owner => descriptor.GetBaseValue((IManagedObject)owner);
            }
        }
    }

    public static IReadOnlyCollection<Type> GetRegisteredBaseTypes()
    {
        lock (Sync)
        {
            return DiscoveredBaseTypes.ToArray();
        }
    }

    public static IReadOnlyDictionary<string, Type> GetDerivedTypes(Type baseType)
    {
        ArgumentNullException.ThrowIfNull(baseType);
        return TypeAlias.TryGetValue(baseType, out var aliases)
            ? new Dictionary<string, Type>(aliases, StringComparer.Ordinal)
            : new Dictionary<string, Type>(StringComparer.Ordinal);
    }

    public static bool TryResolveType(Type baseType, string typeName, out Type? resolvedType)
    {
        ArgumentNullException.ThrowIfNull(baseType);
        resolvedType = null;
        if (string.IsNullOrWhiteSpace(typeName) || !TypeAlias.TryGetValue(baseType, out var aliases))
        {
            return false;
        }

        var trimmed = typeName.Trim();
        if (aliases.TryGetValue(trimmed, out resolvedType))
        {
            return true;
        }

        foreach (var (alias, candidate) in aliases)
        {
            if (string.Equals(alias, trimmed, StringComparison.OrdinalIgnoreCase)
                || string.Equals(candidate.Name, trimmed, StringComparison.OrdinalIgnoreCase)
                || string.Equals(candidate.FullName, trimmed, StringComparison.OrdinalIgnoreCase))
            {
                resolvedType = candidate;
                return true;
            }
        }

        return false;
    }

    public static bool TryResolveAnyPolymorphicType(string typeName, out Type? resolvedType)
    {
        resolvedType = null;
        if (string.IsNullOrWhiteSpace(typeName))
        {
            return false;
        }

        var trimmed = typeName.Trim();
        foreach (var aliases in TypeAlias.Values)
        {
            if (aliases.TryGetValue(trimmed, out resolvedType))
            {
                return true;
            }
        }

        foreach (var aliases in TypeAlias.Values)
        {
            foreach (var (alias, candidate) in aliases)
            {
                if (string.Equals(alias, trimmed, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(candidate.Name, trimmed, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(candidate.FullName, trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    resolvedType = candidate;
                    return true;
                }
            }
        }

        return false;
    }

    public static string? GetTypeDiscriminator(Type baseType, Type concreteType)
    {
        ArgumentNullException.ThrowIfNull(baseType);
        ArgumentNullException.ThrowIfNull(concreteType);
        if (!TypeAlias.TryGetValue(baseType, out var aliases))
        {
            return null;
        }

        foreach (var (alias, candidate) in aliases)
        {
            if (candidate == concreteType)
            {
                return alias;
            }
        }

        return null;
    }

    public static string? GetTypeDiscriminator(Type concreteType)
    {
        ArgumentNullException.ThrowIfNull(concreteType);
        foreach (var aliases in TypeAlias.Values)
        {
            foreach (var (alias, candidate) in aliases)
            {
                if (candidate == concreteType)
                {
                    return alias;
                }
            }
        }

        return concreteType.GetCustomAttribute<AutoJsonTypeNameAttribute>()?.Name;
    }

    private static void JsonTypeInfoResolverModifier(JsonTypeInfo info)
    {
        if (info.Kind == JsonTypeInfoKind.None || !TypeAlias.TryGetValue(info.Type, out var alias))
        {
            return;
        }

        info.PolymorphismOptions ??= new JsonPolymorphismOptions
        {
            TypeDiscriminatorPropertyName = "$type"
        };

        foreach (var (name, type) in alias)
        {
            info.PolymorphismOptions.DerivedTypes.Add(new JsonDerivedType(type, name));
        }
    }

    public static void DiscoverAndRegisterForAssembly(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        lock (Sync)
        {
            var types = assembly.DefinedTypes.ToArray();
            var bases = types.Where(x => x.GetCustomAttribute<AutoJsonPolymorphicAttribute>() != null).ToHashSet<Type>();
            var targetTypes = types
                .Where(type => type.IsClass && !type.IsAbstract && !type.ContainsGenericParameters);

            // 先验证整份插件，避免某个别名冲突后残留已注册的类型。
            var additions = new Dictionary<(Type Base, string Name), Type>();
            foreach (var type in targetTypes)
            {
                var name = type.GetCustomAttribute<AutoJsonTypeNameAttribute>()?.Name
                    ?? $"{type.FullName};assembly={type.Assembly.GetName().Name}";
                foreach (var baseType in GetAllBaseTypes(type).Where(t => DiscoveredBaseTypes.Contains(t) || bases.Contains(t)))
                {
                    if ((additions.TryGetValue((baseType, name), out var registeredType) ||
                         TypeAlias.TryGetValue(baseType, out var aliases) && aliases.TryGetValue(name, out registeredType))
                        && registeredType != type)
                    {
                        throw new InvalidOperationException($"类型别名 {name} 已用于 {registeredType.FullName}。");
                    }
                    additions[(baseType, name)] = type;
                }
            }
            DiscoveredBaseTypes.UnionWith(bases);
            foreach (var (key, type) in additions)
            {
                TypeAlias.GetOrAdd(key.Base, _ => new ConcurrentDictionary<string, Type>())[key.Name] = type;
            }

            Interlocked.Increment(ref _registrationVersion);
        }

        ConfigureFileHelper.InvalidateSerializerOptions();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void DiscoverAndRegisterForCurrentAssembly()
    {
        DiscoverAndRegisterForAssembly(Assembly.GetCallingAssembly());
    }
}
