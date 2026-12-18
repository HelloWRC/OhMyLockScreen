using System.IO.Pipes;
using OhMyLockScreen.Core.Abstractions.Services.Audio;
using OhMyLockScreen.Core.Services.Audio;
using OhMyLockScreen.FutariNo.Hosting;
using OhMyLockScreen.Services.Audio;

namespace OhMyLockScreen.FutariNo.Services.Audio;

internal sealed class AudioSpectrumHost(AudioSpectrumService spectrum, AppContainerPipe pipes)
    : IAudioSpectrumRpc, IDisposable
{
    private readonly CancellationTokenSource _shutdown = new();
    private int _disposed;

    public async Task SubscribeAudioSpectrumAsync(Guid subscriptionId, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(subscriptionId, Guid.Empty);
        using var subscription = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
        var pipeName = AudioSpectrumProtocol.PipeNamePrefix + subscriptionId.ToString("N");
        subscription.CancelAfter(TimeSpan.FromSeconds(10));
        await using var pipe = await pipes.ConnectAsync(pipeName, PipeDirection.Out, subscription.Token)
            .ConfigureAwait(false);
        using var lease = spectrum.Acquire();
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1d / 30));
        AudioSpectrumTrace.Write($"Serving spectrum client {subscriptionId}");
        try
        {
            do
            {
                subscription.CancelAfter(TimeSpan.FromSeconds(3));
                await AudioSpectrumProtocol.WriteAsync(pipe, spectrum.State, subscription.Token).ConfigureAwait(false);
            }
            while (await timer.WaitForNextTickAsync(subscription.Token).ConfigureAwait(false));
        }
        catch (IOException exception)
        {
            AudioSpectrumTrace.Write($"Spectrum client {subscriptionId} disconnected: {exception.Message}");
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _shutdown.Cancel();
            _shutdown.Dispose();
        }
    }
}
