namespace OhMyLockScreen.Core.Models.Rpc;

/// <summary>在支持固定参数组的 Windows 版本上，只通过包私有目录交接一次性连接信息。</summary>
public sealed record FutariNoStartup(Guid SessionId, int ProcessId, string Proof)
{
    public const string DirectoryName = "FutariNo";
    public const string ParameterGroupId = "ServiceHost";
    public const string Argument = "--service-host";
    public const string RequestExtension = ".start";
    public const string DesktopRequestExtension = ".desktop";
    public const string HostLease = "service.lock";
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    public static string PipeName(Guid sessionId) => $"OhMyLockScreen.FutariNo.{sessionId:N}";
}
