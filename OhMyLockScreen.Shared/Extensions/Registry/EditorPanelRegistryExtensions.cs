using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OhMyLockScreen.Shared.Abstractions.Controls;
using OhMyLockScreen.Shared.Attributes;
using OhMyLockScreen.Shared.Models.Editor;
using OhMyLockScreen.Shared.Services.Registry;

namespace OhMyLockScreen.Shared.Extensions.Registry;

public static class EditorPanelRegistryExtensions
{
    public static IServiceCollection AddEditorPanel<T>(this IServiceCollection services) where T : EditorPanelPageBase
    {
        ArgumentNullException.ThrowIfNull(services);

        var type = typeof(T);
        if (!type.IsVisible || type.IsAbstract || type.GetConstructors().Length == 0)
        {
            throw new ArgumentException($"编辑器面板 {type.FullName} 必须是具有公开构造函数的公开具体类型。");
        }

        var info = type.GetCustomAttribute<EditorPanelInfoAttribute>()
            ?? throw new ArgumentException($"编辑器面板 {type.FullName} 缺少注册信息。");
        ArgumentException.ThrowIfNullOrWhiteSpace(info.Id);
        ArgumentException.ThrowIfNullOrWhiteSpace(info.Name);
        if (!Enum.IsDefined(info.Group))
        {
            throw new ArgumentOutOfRangeException(nameof(info.Group));
        }

        if (services.Any(descriptor => descriptor.ServiceType == typeof(EditorPanelRegistration)
            && descriptor.ImplementationInstance is EditorPanelRegistration panel && panel.Info.Id == info.Id))
        {
            throw new ArgumentException($"编辑器面板 ID {info.Id} 已被占用。");
        }

        services.TryAddSingleton<EditorPanelRegistry>();
        services.AddSingleton(new EditorPanelRegistration(type, info));
        return services.AddTransient<T>();
    }
}
