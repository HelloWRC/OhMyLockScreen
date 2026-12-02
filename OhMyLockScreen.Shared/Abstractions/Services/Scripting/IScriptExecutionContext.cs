namespace OhMyLockScreen.Shared.Abstractions.Services.Scripting;

/// <summary>单次脚本执行上下文，供脚本全局工厂与扩展按需访问宿主服务和日志通道。</summary>
public interface IScriptExecutionContext
{
    IServiceProvider Services { get; }

    CancellationToken CancellationToken { get; }

    void Log(string level, string message);
}
