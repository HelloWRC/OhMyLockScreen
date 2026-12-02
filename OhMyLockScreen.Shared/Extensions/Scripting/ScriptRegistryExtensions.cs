using Microsoft.Extensions.DependencyInjection;
using OhMyLockScreen.Shared.Abstractions.Services.Scripting;
using OhMyLockScreen.Shared.Models.Scripting;

namespace OhMyLockScreen.Shared.Extensions.Scripting;

/// <summary>向脚本服务注册类型映射、全局对象及 omls 扩展的 DI 扩展方法。</summary>
public static class ScriptRegistryExtensions
{
    public static IServiceCollection AddScriptType<T>(this IServiceCollection services, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var type = typeof(T);
        var alias = string.IsNullOrWhiteSpace(name) ? type.Name : name.Trim();
        return services.AddScriptType(alias, type);
    }

    public static IServiceCollection AddScriptType(this IServiceCollection services, string name, Type type)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(type);
        return services.AddSingleton(new ScriptTypeRegistration(name.Trim(), type));
    }

    public static IServiceCollection AddScriptGlobal(
        this IServiceCollection services,
        string name,
        Func<IScriptExecutionContext, object?> factory)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(factory);
        return services.AddSingleton(new ScriptGlobalRegistration(name.Trim(), factory));
    }

    public static IServiceCollection AddScriptOmlsExtension(
        this IServiceCollection services,
        string name,
        Func<IScriptExecutionContext, object?> factory)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(factory);
        return services.AddSingleton(new ScriptOmlsExtensionRegistration(name.Trim(), factory));
    }

    public static IServiceCollection AddScriptContributor<TContributor>(this IServiceCollection services)
        where TContributor : class, IScriptHostContributor
    {
        ArgumentNullException.ThrowIfNull(services);
        return services.AddSingleton<IScriptHostContributor, TContributor>();
    }
}
