using System.IO.Pipes;
using OhMyLockScreen.Models.Scene;
using OhMyLockScreen.Shared.Abstractions.Controls;
using OhMyLockScreen.Shared.Abstractions.Controls.Scene;
using OhMyLockScreen.Core.Abstractions.Services.Audio;
using OhMyLockScreen.Shared.Abstractions.Services.Media;
using OhMyLockScreen.Shared.Attributes.Scene;

// Real composition rendering and platform interop run in ComponentBackgroundPreview.
namespace OhMyLockScreen.Controls.Components
{
    [ComponentInfo(Id, "音频频谱")]
    public sealed class AudioSpectrumComponent : ComponentBase<AudioSpectrumComponentSettings>
    {
        public const string Id = "omls.components.audioSpectrum";
        public AudioSpectrumComponent(IAudioSpectrumService spectrum, IMediaStateService media)
        {
            ArgumentNullException.ThrowIfNull(spectrum);
            ArgumentNullException.ThrowIfNull(media);
        }
    }

    public sealed class AudioSpectrumSettingsControl : ControlWithSettingsBase<AudioSpectrumComponentSettings>;
}

namespace OhMyLockScreen.FutariNo.Hosting
{
    internal sealed class AppContainerPipe
    {
        public async Task<NamedPipeClientStream> ConnectAsync(string pipeName, PipeDirection direction, CancellationToken token)
        {
            var pipe = new NamedPipeClientStream(".", @"LOCAL\" + pipeName, direction, PipeOptions.Asynchronous);
            try
            {
                await pipe.ConnectAsync(token);
                return pipe;
            }
            catch
            {
                await pipe.DisposeAsync();
                throw;
            }
        }
    }
}
