using Microsoft.Extensions.DependencyInjection;
using OhMyLockScreen.Shared.Abstractions.Services.Scripting;

namespace OhMyLockScreen.Shared.Extensions.Scripting;

public static class JsDriverRegistryExtensions
{
    /// <summary>名称使用脚本中的完整 hook 名，例如 useSpeed。</summary>
    public static IServiceCollection AddJsDriverSource<T>(this IServiceCollection services, string name,
        Func<IServiceProvider, IJsDriverSource<T>> factory, string? description = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(factory);
        return services.AddSingleton(new JsDriverSourceRegistration(name, typeof(T), provider =>
        {
            var source = factory(provider);
            return new JsDriverSourceBinding(() => source.GetValue(), source.Subscribe);
        }, description));
    }

    public static IServiceCollection AddJsDriverTransform<TTransform>(this IServiceCollection services)
        where TTransform : class, IJsDriverTransform =>
        services.AddSingleton<IJsDriverTransform, TTransform>();

    public static IServiceCollection AddJsDriverTransform<T, TResult>(this IServiceCollection services,
        string name, Func<T, TResult> transform, string? description = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(transform);
        return services.AddSingleton<IJsDriverTransform>(new UnaryTransform<T, TResult>(name, transform, description));
    }

    public static IServiceCollection AddJsDriverConverter<TConverter>(this IServiceCollection services)
        where TConverter : class, IJsDriverConverter =>
        services.AddSingleton<IJsDriverConverter, TConverter>();

    private sealed class UnaryTransform<T, TResult>(
        string name, Func<T, TResult> transform, string? description) : IJsDriverTransform
    {
        public string Name => name;
        public string? Description => description;
        public Type ReturnType => typeof(TResult);
        public IReadOnlyList<JsDriverParameter> Parameters { get; } = new JsDriverParameter[] { new("value", typeof(T)) };
        public object? Invoke(IJsDriverArguments arguments) => transform(arguments.Get<T>(0));
    }
}

internal sealed record JsDriverSourceRegistration(
    string Name, Type ValueType, Func<IServiceProvider, JsDriverSourceBinding> Create, string? Description);

internal sealed record JsDriverSourceBinding(Func<object?> Read, Func<Action, IDisposable> Subscribe);
