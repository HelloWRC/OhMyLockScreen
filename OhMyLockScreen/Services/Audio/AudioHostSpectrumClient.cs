using System.IO.Pipes;
using OhMyLockScreen.Core.Abstractions.Services.Audio;
using OhMyLockScreen.Core.Models.Audio;
using OhMyLockScreen.Core.Services.Audio;

namespace OhMyLockScreen.Services.Audio;

internal static class AudioHostSpectrumClient
{
    internal static async Task CaptureAsync(
        IAudioSpectrumRpc rpc,
        Action<AudioSpectrumSnapshot> publish,
        CancellationToken cancellationToken)
    {
        var id = Guid.NewGuid();
        using var subscription = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var pipe = new NamedPipeServerStream(AudioSpectrumProtocol.PipePrefix + id.ToString("N"),
            PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var control = SubscribeAsync();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(subscription.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            await pipe.WaitForConnectionAsync(timeout.Token).ConfigureAwait(false);
            while (true)
            {
                var frame = await AudioSpectrumProtocol.ReadAsync(pipe, subscription.Token).ConfigureAwait(false);
                subscription.Token.ThrowIfCancellationRequested();
                publish(frame);
            }
        }
        finally
        {
            // 任意一条通道断开都结束另一条，避免取消时另发 RPC 意外拉起新宿主。
            await subscription.CancelAsync().ConfigureAwait(false);
            await pipe.DisposeAsync().ConfigureAwait(false);
            await control.ConfigureAwait(false);
        }

        async Task SubscribeAsync()
        {
            try
            {
                await rpc.SubscribeAudioSpectrumAsync(id, subscription.Token).ConfigureAwait(false);
            }
            finally
            {
                await subscription.CancelAsync().ConfigureAwait(false);
            }
        }
    }
}
