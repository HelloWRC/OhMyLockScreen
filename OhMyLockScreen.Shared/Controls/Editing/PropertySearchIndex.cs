using System.Collections.Concurrent;
using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Models.Scene;

namespace OhMyLockScreen.Shared.Controls.Editing;

internal sealed class PropertySearchIndex
{
    private readonly ILookup<(Type? Control, Type Settings), PropertySearchEntry> _custom;
    private readonly ConcurrentDictionary<(Type? Control, Type Settings), IReadOnlyList<PropertySearchEntry>> _cache = new();

    public PropertySearchIndex(IEnumerable<PropertySearch.Registration> registrations)
    {
        _custom = registrations
            .SelectMany(item => item.Entries, (item, entry) => (item, entry))
            .ToLookup(pair => ((Type?)pair.item.ControlType, pair.item.SettingsType), pair => pair.entry);
    }

    internal IReadOnlyList<PropertySearchEntry> GetEntries(Type? controlType, Type? settingsType) =>
        _cache.GetOrAdd((controlType, settingsType ?? typeof(object)), BuildEntries);

    private IReadOnlyList<PropertySearchEntry> BuildEntries((Type? Control, Type Settings) key)
    {
        var entries = new Dictionary<string, PropertySearchEntry>(StringComparer.Ordinal);
        // 图层的名称、锁定和显隐由场景树维护，只有布局控件声明的入口属于属性窗格。
        if (typeof(IManagedObject).IsAssignableFrom(key.Settings) && !typeof(LayerSettings).IsAssignableFrom(key.Settings))
        {
            foreach (var field in EditorField.Enumerate(key.Settings))
            {
                var name = field.Property.Name;
                entries.Add(name, new PropertySearchEntry(name, field.Metadata.Name ?? name, field.Metadata.Description)
                {
                    Field = field
                });
            }
        }

        foreach (var entry in _custom[key])
        {
            entries[entry.Key] = entries.TryGetValue(entry.Key, out var original)
                ? entry with { Description = entry.Description ?? original.Description, Field = original.Field }
                : entry;
        }
        return Array.AsReadOnly(entries.Values.ToArray());
    }

    internal string? GetPrerequisite(PropertySearchEntry entry, object? settings) =>
        HiddenBy(entry, settings)?.Property.Name ?? entry.Prerequisite;

    internal string? GetHint(PropertySearchEntry entry, object? settings)
    {
        if (HiddenBy(entry, settings) is not { } prerequisite) return entry.Hint;
        var name = prerequisite.Metadata.Name ?? prerequisite.Property.Name;
        if (entry.Field?.Visible is { Value: bool required } condition)
            return required != condition.NotEqual ? $"请先开启「{name}」" : $"请先关闭「{name}」";
        return $"请先调整「{name}」";
    }

    private static EditorField? HiddenBy(PropertySearchEntry entry, object? settings)
    {
        if (entry.Field is not { Visible: { } condition } field) return null;
        var type = settings?.GetType() ?? field.Property.OwnerType;
        if (!ManagedProperty.GetRegistered(type).TryGetValue(condition.Property, out var prerequisite)) return null;
        if (settings is IManagedObject source)
            return field.Matches(source, condition) ? null : EditorField.Get(prerequisite);

        // 尚未添加时只读声明的默认值。不能为生成提示构造设置或执行默认值工厂。
        if (prerequisite.Declaration.DefaultValueFactory != null) return null;
        var value = prerequisite.Declaration.DefaultValue;
        if (value == null && prerequisite.ValueType.IsValueType)
        {
            if (prerequisite.ValueType == typeof(bool)) value = false;
            else if (prerequisite.ValueType.IsEnum) value = Enum.ToObject(prerequisite.ValueType, 0);
            else return null;
        }
        return Equals(value, condition.Value) != condition.NotEqual ? null : EditorField.Get(prerequisite);
    }
}
