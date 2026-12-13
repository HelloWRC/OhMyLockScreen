namespace LibVLCSharp.Shared
{
    public interface IVideoView
    {
        MediaPlayer? MediaPlayer { get; set; }
    }

    public enum FromType
    {
        FromPath
    }

    public enum Position
    {
        Disable
    }

    public enum VLCState
    {
        Opening,
        Buffering,
        Playing,
        Paused,
        Ended,
        Stopped
    }

    public sealed class LibVLC(params string[] options) : IDisposable
    {
        public string[] Options { get; } = options;
        public bool IsDisposed { get; private set; }
        public void Dispose() => IsDisposed = true;
    }

    public sealed class Media(LibVLC libVlc, string source, FromType type) : IDisposable
    {
        public LibVLC LibVlc { get; } = libVlc;
        public string Source { get; } = source;
        public FromType Type { get; } = type;
        public List<string> Options { get; } = [];
        public MediaTrack[] Tracks { get; set; } = [];
        public void AddOption(string option) => Options.Add(option);
        public void Dispose()
        {
        }
    }

    public sealed class MediaPlayerVoutEventArgs(uint count) : EventArgs
    {
        public uint Count { get; } = count;
    }

    public enum TrackType
    {
        Audio,
        Video
    }

    public sealed record TrackDescription(int Id);

    public enum VideoOrientation { TopLeft, LeftTop, LeftBottom, RightTop, RightBottom }
    public readonly record struct VideoTrack(uint Width, uint Height, uint SarNum = 1, uint SarDen = 1,
        VideoOrientation Orientation = VideoOrientation.TopLeft);
    public readonly record struct MediaTrackData(VideoTrack Video);
    public readonly record struct MediaTrack(TrackType TrackType, int Id, MediaTrackData Data);

    public sealed class MediaPlayerESAddedEventArgs(TrackType type) : EventArgs
    {
        public TrackType Type { get; } = type;
    }

    public sealed class MediaPlayer(LibVLC libVlc) : IDisposable
    {
        public static bool FailOnPlay { get; set; }
        public LibVLC LibVlc { get; } = libVlc;
        private bool _autoSelectAudio;
        public int AudioTrack { get; private set; } = -1;
        public int VideoTrack => 1;
        public TrackDescription[] AudioTrackDescription { get; private set; } = [];
        public bool IsPlaying { get; private set; }
        public VLCState State { get; private set; } = VLCState.Stopped;
        public bool IsDisposed { get; private set; }
        public string? CropGeometry { get; set; }
        public Media? Media { get; private set; }
        public int PlayCalls { get; private set; }
        public int StopCalls { get; private set; }
        public uint VoutCount { get; private set; }
        public string? CropAtPlay { get; private set; }
        public bool InNativeCallback { get; private set; }
        public object EventSender { get; } = new();
        public event EventHandler<EventArgs>? EncounteredError;
        public event EventHandler<EventArgs>? EndReached;
        public event EventHandler<MediaPlayerVoutEventArgs>? Vout;
        public event EventHandler<MediaPlayerESAddedEventArgs>? ESAdded;
        public int Subscribers => (EncounteredError?.GetInvocationList().Length ?? 0)
            + (EndReached?.GetInvocationList().Length ?? 0)
            + (Vout?.GetInvocationList().Length ?? 0)
            + (ESAdded?.GetInvocationList().Length ?? 0);

        public void SetVideoTitleDisplay(Position position, uint timeout)
        {
        }
        public bool Play(Media media)
        {
            Media = media;
            return Play();
        }

        public bool Play()
        {
            if (InNativeCallback)
            {
                throw new InvalidOperationException("Playback was restarted inside a native callback.");
            }

            CropAtPlay = CropGeometry;
            _autoSelectAudio = Media?.Options.Contains(":audio-language=none") != true;
            AudioTrack = -1;
            AudioTrackDescription = [];
            PlayCalls++;
            IsPlaying = !FailOnPlay;
            State = IsPlaying ? VLCState.Playing : VLCState.Stopped;
            return IsPlaying;
        }

        public void DiscoverAudio(int id)
        {
            AudioTrackDescription = [new(-1), new(id)];
            AudioTrack = _autoSelectAudio ? id : -1;
            InNativeCallback = true;
            try
            {
                ESAdded?.Invoke(EventSender, new(TrackType.Audio));
            }
            finally
            {
                InNativeCallback = false;
            }
        }

        public bool SetAudioTrack(int id)
        {
            if (InNativeCallback || IsDisposed)
            {
                throw new InvalidOperationException("Invalid audio track selection during a callback or after release.");
            }

            if (!AudioTrackDescription.Any(track => track.Id == id))
            {
                return false;
            }

            AudioTrack = id;
            return true;
        }

        public void SetPause(bool pause)
        {
            IsPlaying = !pause;
            State = pause ? VLCState.Paused : VLCState.Playing;
        }
        public void Stop()
        {
            if (InNativeCallback)
            {
                throw new InvalidOperationException("Playback was stopped inside a native callback.");
            }

            StopCalls++;
            IsPlaying = false;
            State = VLCState.Stopped;
        }

        public void Fail() => EncounteredError?.Invoke(EventSender, EventArgs.Empty);
        public void OutputVideo(uint count = 1)
        {
            VoutCount = count;
            Vout?.Invoke(EventSender, new MediaPlayerVoutEventArgs(count));
        }

        public void Finish()
        {
            IsPlaying = false;
            State = VLCState.Ended;
            InNativeCallback = true;
            try
            {
                OutputVideo(0);
                EndReached?.Invoke(EventSender, EventArgs.Empty);
            }
            finally
            {
                InNativeCallback = false;
            }
        }
        public void Dispose() => IsDisposed = true;
    }
}

namespace LibVLCSharp.Platforms.Windows
{
    public sealed class InitializedEventArgs(string[] options) : EventArgs
    {
        public string[] SwapChainOptions { get; } = options;
    }

}
