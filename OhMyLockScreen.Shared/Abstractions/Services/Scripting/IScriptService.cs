using OhMyLockScreen.Shared.Models.Scripting;

namespace OhMyLockScreen.Shared.Abstractions.Services.Scripting;

/// <summary>提供受控 JavaScript 脚本执行与插件类型/扩展注册能力，不向插件契约暴露具体脚本引擎实现。</summary>
public interface IScriptService
{
    Task<ScriptExecutionResult> ExecuteAsync(
        string script,
        ScriptExecutionOptions? options = null,
        CancellationToken cancellationToken = default);

    IReadOnlyDictionary<string, Type> GetRegisteredTypes();

    void RegisterType(string name, Type type);

    void RegisterGlobal(string name, Func<IScriptExecutionContext, object?> factory);

    void RegisterOmlsExtension(string name, Func<IScriptExecutionContext, object?> factory);

    void RegisterContributor(IScriptHostContributor contributor);
}
