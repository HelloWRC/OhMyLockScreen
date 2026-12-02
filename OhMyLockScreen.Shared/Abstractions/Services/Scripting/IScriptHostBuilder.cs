namespace OhMyLockScreen.Shared.Abstractions.Services.Scripting;

/// <summary>脚本宿主扩展注册构建器。</summary>
public interface IScriptHostBuilder
{
    IScriptHostBuilder AddType(string name, Type type);

    IScriptHostBuilder AddType<T>(string? name = null);

    IScriptHostBuilder AddGlobal(string name, Func<IScriptExecutionContext, object?> factory);

    IScriptHostBuilder AddOmlsExtension(string name, Func<IScriptExecutionContext, object?> factory);
}
