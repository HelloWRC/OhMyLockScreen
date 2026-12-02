namespace OhMyLockScreen.Shared.Abstractions.Services.Scripting;

/// <summary>允许插件向脚本引擎批量注册类型映射、顶层全局对象与 omls 扩展接口。</summary>
public interface IScriptHostContributor
{
    void Configure(IScriptHostBuilder builder);
}
