using PolyType;
using StreamJsonRpc;

namespace OhMyLockScreen.Core.Abstractions.Services.Audio;

[JsonRpcContract, GenerateShape(IncludeMethods = MethodShapeFlags.PublicInstance)]
public partial interface IAudioSpectrumRpc
{
    /// <summary>订阅持续至调用取消或数据管道关闭。频谱帧仅通过该订阅的二进制管道传输。</summary>
    Task SubscribeAudioSpectrumAsync(Guid subscriptionId, CancellationToken cancellationToken);
}
