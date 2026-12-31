using Microsoft.Extensions.DependencyInjection;
using Windows.UI.Xaml.Controls;

namespace OhMyLockScreen.Shared.Controls.Editing;

/// <summary>同名 Key 补充托管属性，其他 Key 声明专用入口。TargetKey 可将多个入口定位到同一区域。</summary>
public sealed record PropertySearchEntry(
    string Key,
    string Name,
    string? Description = null,
    string? Keywords = null,
    string? Prerequisite = null,
    string? Hint = null,
    string? TargetKey = null)
{
    internal EditorField? Field { get; init; }
}

public static partial class PropertySearch
{
    internal sealed record Registration(Type ControlType, Type SettingsType, PropertySearchEntry[] Entries);

    /// <summary>为指定设置控件和模型注册搜索文本。仅注册元数据，特性添加前也可搜索。</summary>
    public static IServiceCollection AddPropertySearch<TControl, TSettings>(this IServiceCollection services,
        params PropertySearchEntry[] entries)
        where TControl : UserControl
        where TSettings : class
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(entries);
        var keys = services.Select(item => item.ImplementationInstance).OfType<Registration>()
            .Where(item => item.ControlType == typeof(TControl) && item.SettingsType == typeof(TSettings))
            .SelectMany(item => item.Entries)
            .Select(entry => entry.Key)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            ArgumentNullException.ThrowIfNull(entry);
            ArgumentException.ThrowIfNullOrWhiteSpace(entry.Key);
            ArgumentException.ThrowIfNullOrWhiteSpace(entry.Name);
            if (!keys.Add(entry.Key))
                throw new ArgumentException($"重复的属性搜索标识：{entry.Key}", nameof(entries));
        }

        return services.AddSingleton(new Registration(typeof(TControl), typeof(TSettings), [.. entries]));
    }
}
