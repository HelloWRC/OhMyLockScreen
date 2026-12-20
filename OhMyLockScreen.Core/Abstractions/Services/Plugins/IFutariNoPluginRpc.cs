using OhMyLockScreen.Core.Models.Plugins;
using PolyType;
using StreamJsonRpc;

namespace OhMyLockScreen.Core.Abstractions.Services.Plugins;

[JsonRpcContract, GenerateShape(IncludeMethods = MethodShapeFlags.PublicInstance)]
public partial interface IFutariNoPluginRpc
{
    Task<FutariNoPluginStatus> GetFutariNoPluginStatusAsync(
        string pluginId, CancellationToken cancellationToken = default);

    /// <summary>插件显式申请使用系统集成权限。FutariNo 在桌面上询问用户，用户允许后需完整重启主应用才能生效。</summary>
    Task<FutariNoPluginStatus> RequestFutariNoPluginAsync(
        string pluginId, CancellationToken cancellationToken = default);

    /// <summary>仅请求打开系统集成权限管理对话框，调用方不能替用户作出选择。</summary>
    Task<FutariNoPluginStatus> ManageFutariNoPluginAsync(
        string pluginId, CancellationToken cancellationToken = default);
}
