namespace OhMyLockScreen.Core.Services.Rpc;

/// <summary>未能取得就绪连接，调用尚未提交。</summary>
public sealed class RpcUnavailableException(string message, Exception? innerException = null)
    : IOException(message, innerException);

/// <summary>释放旧会话的资源时，不应为此启动新宿主。</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class RpcConnectedOnlyAttribute : Attribute;
