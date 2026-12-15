namespace OhMyLockScreen.VideoSurface;

public sealed class VideoLoopEventArgs : EventArgs
{
    public bool Cancel { get; set; }
}

public sealed class VideoSurface : Windows.UI.Xaml.Controls.Grid
{
    private string? _source;
    public string? Source
    {
        get => _source;
        set
        {
            Close();
            _source = value;
            if (value != null)
            {
                Session = new Playback(this);
            }
        }
    }

    internal Playback? Session { get; private set; }
    public bool IsLooping { get; set; }
    public bool IsMuted { get; set; } = true;
    public event EventHandler<Exception>? Failed;
    public event EventHandler<VideoLoopEventArgs>? LoopBoundary;
    public event EventHandler? Ended;

    public void Play() => Session?.Play();
    public void Pause() => Session?.Pause();
    public void Trim() { }

    public void Close()
    {
        Session?.Close();
        Session = null;
        _source = null;
    }

    internal sealed class Playback(VideoSurface owner)
    {
        public int Cycles { get; private set; }
        public bool IsDisposed { get; private set; }
        public bool IsPlaying { get; private set; }
        public bool Audible => IsPlaying && !owner.IsMuted;
        private bool _ended;

        internal void Play()
        {
            if (_ended || Cycles == 0)
            {
                Cycles++;
            }

            _ended = false;
            IsPlaying = true;
        }

        internal void Pause() => IsPlaying = false;

        internal void Close()
        {
            Pause();
            IsDisposed = true;
        }

        internal void Fail()
        {
            if (!IsDisposed)
            {
                owner.Failed?.Invoke(owner, new InvalidDataException("Invalid video"));
            }
        }

        internal void Finish()
        {
            owner.Dispatcher.Drain();
            if (!IsPlaying)
            {
                return;
            }

            var args = new VideoLoopEventArgs();
            owner.LoopBoundary?.Invoke(owner, args);
            if (owner.IsLooping && !args.Cancel)
            {
                Cycles++;
                return;
            }
            Pause();
            _ended = true;
            owner.Ended?.Invoke(owner, EventArgs.Empty);
        }
    }
}
