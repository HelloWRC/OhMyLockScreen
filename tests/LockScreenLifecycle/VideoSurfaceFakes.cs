using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Stretch = Windows.UI.Xaml.Media.Stretch;

namespace OhMyLockScreen.VideoSurface
{
    internal sealed class RenderingSubscription : IDisposable
    {
        private readonly EventHandler<object> _handler;

        internal RenderingSubscription(EventHandler<object> handler)
        {
            _handler = handler;
            CompositionTarget.Rendering += _handler;
        }

        public void Dispose() => CompositionTarget.Rendering -= _handler;
    }

    public sealed class VideoLoopEventArgs : EventArgs
    {
        public bool Cancel { get; set; }
    }

    public sealed class VideoPlaybackClock
    {
        private TimeSpan _position;
        private bool _playing;
        private long _revision;

        public TimeSpan Position => _position;
        public bool IsPlaying => _playing;
        internal long Revision => _revision;
        internal event Action? Changed;

        public void Play()
        {
            if (_playing)
            {
                return;
            }

            _playing = true;
            Changed?.Invoke();
        }

        public void Pause()
        {
            if (!_playing)
            {
                return;
            }

            _playing = false;
            Changed?.Invoke();
        }

        public void Seek(TimeSpan position)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(position, TimeSpan.Zero);
            _position = position;
            _revision++;
            Changed?.Invoke();
        }

        internal void Advance(TimeSpan delta)
        {
            if (_playing && delta > TimeSpan.Zero)
            {
                _position += delta;
            }
        }
    }

    public sealed class VideoSurface : Grid
    {
        private readonly VideoPlaybackClock _privateClock = new();
        private VideoPlaybackClock _clock;
        private string? _source;

        public VideoSurface()
        {
            _clock = _privateClock;
            _clock.Changed += OnClockChanged;
        }

        public string? Source
        {
            get => _source;
            set
            {
                Close();
                _source = value;
                if (value != null)
                {
                    Session = new Playback(this, _clock.Revision);
                }
            }
        }

        public VideoPlaybackClock Clock
        {
            get => _clock;
            set
            {
                ArgumentNullException.ThrowIfNull(value);
                if (ReferenceEquals(_clock, value))
                {
                    return;
                }

                _clock.Changed -= OnClockChanged;
                _clock = value;
                _clock.Changed += OnClockChanged;
                Session?.SyncClock(_clock.Revision);
            }
        }

        public void UsePrivateClock()
        {
            if (ReferenceEquals(_clock, _privateClock))
            {
                return;
            }

            var position = Session != null ? _clock.Position : TimeSpan.Zero;
            _clock.Changed -= OnClockChanged;
            _privateClock.Pause();
            _privateClock.Seek(position);
            _clock = _privateClock;
            _clock.Changed += OnClockChanged;
            Session?.SyncClock(_clock.Revision);
        }

        public void Resync() => Session?.Resync(_clock.Revision);

        internal bool IsUsingPrivateClock => ReferenceEquals(_clock, _privateClock);
        internal Playback? Session { get; private set; }
        public bool IsLooping { get; set; } = true;
        public bool IsMuted { get; set; } = true;
        public Stretch Stretch { get; set; } = Stretch.UniformToFill;
        public TimeSpan Position => _clock.Position;
        public bool IsSoftwareRendering { get; private set; }

        public event EventHandler? Opened;
        public event EventHandler<Exception>? Failed;
        public event EventHandler<VideoLoopEventArgs>? LoopBoundary;
        public event EventHandler? Ended;
        public event EventHandler? SoftwareRenderingChanged;

        internal void RaiseOpened() => Opened?.Invoke(this, EventArgs.Empty);

        internal void SetSoftwareRendering(bool active)
        {
            if (IsSoftwareRendering == active)
            {
                return;
            }

            IsSoftwareRendering = active;
            SoftwareRenderingChanged?.Invoke(this, EventArgs.Empty);
        }

        public void Play() => Session?.Play();
        public void Pause() => Session?.Pause();
        public void Trim() { }

        public void Close()
        {
            Session?.Close();
            Session = null;
            _source = null;
            _privateClock.Pause();
            _privateClock.Seek(TimeSpan.Zero);
            SetSoftwareRendering(false);
        }

        private void OnClockChanged() => Session?.OnClockChanged(_clock.Revision);

        internal sealed class Playback
        {
            private readonly VideoSurface _owner;
            private long _revision;
            private bool _ended;

            internal Playback(VideoSurface owner, long revision)
            {
                _owner = owner;
                _revision = revision;
                if (owner._clock.IsPlaying)
                {
                    Cycles = 1;
                }
            }

            public int Cycles { get; private set; }
            public bool IsDisposed { get; private set; }
            public bool IsPlaying => !IsDisposed && !_ended && _owner._clock.IsPlaying;
            public bool Audible => IsPlaying && !_owner.IsMuted;
            public TimeSpan Position => _owner._clock.Position;

            internal void Play()
            {
                if (IsDisposed)
                {
                    return;
                }

                if (_ended)
                {
                    if (_owner.IsUsingPrivateClock)
                    {
                        _owner._clock.Seek(TimeSpan.Zero);
                    }

                    _ended = false;
                }

                if (Cycles == 0 || !_owner._clock.IsPlaying)
                {
                    if (Cycles == 0 || _owner._clock.Position == TimeSpan.Zero)
                    {
                        Cycles++;
                    }
                }

                _revision = _owner._clock.Revision;
                _owner._clock.Play();
            }

            internal void Pause()
            {
                if (IsDisposed)
                {
                    return;
                }

                _owner._clock.Pause();
            }

            internal void SyncClock(long revision)
            {
                if (IsDisposed)
                {
                    return;
                }

                _revision = revision;
                if (!_ended && _owner._clock.IsPlaying && Cycles == 0)
                {
                    Cycles = 1;
                }
            }

            internal void Resync(long revision)
            {
                if (IsDisposed)
                {
                    return;
                }

                _ended = false;
                _revision = revision;
                if (_owner._clock.IsPlaying && Cycles == 0)
                {
                    Cycles = 1;
                }
            }

            internal void OnClockChanged(long revision)
            {
                if (IsDisposed)
                {
                    return;
                }

                if (revision != _revision)
                {
                    _revision = revision;
                    if (_ended)
                    {
                        _ended = false;
                    }

                    if (_owner._clock.IsPlaying)
                    {
                        Cycles++;
                    }
                }
                else if (!_ended && _owner._clock.IsPlaying && Cycles == 0)
                {
                    Cycles = 1;
                }
            }

            internal void Close()
            {
                IsDisposed = true;
            }

            internal void Fail()
            {
                if (!IsDisposed)
                {
                    _owner.Failed?.Invoke(_owner, new InvalidDataException("Invalid video"));
                }
            }

            internal void Finish()
            {
                _owner.Dispatcher.Drain();
                if (!IsPlaying)
                {
                    return;
                }

                var args = new VideoLoopEventArgs { Cancel = !_owner.IsLooping };
                _owner.LoopBoundary?.Invoke(_owner, args);
                if (IsDisposed)
                {
                    return;
                }

                if (_owner.IsLooping && !args.Cancel)
                {
                    Cycles++;
                    return;
                }

                if (_owner.IsUsingPrivateClock)
                {
                    _owner._clock.Pause();
                }

                _ended = true;
                _owner.Ended?.Invoke(_owner, EventArgs.Empty);
            }
        }
    }
}

namespace Windows.UI.Xaml.Controls
{
    public sealed class Image : FrameworkElement
    {
        public ImageSource? Source { get; set; }
        public Windows.UI.Xaml.Media.Stretch Stretch { get; set; } = Windows.UI.Xaml.Media.Stretch.Uniform;
    }
}

namespace OhMyLockScreen.Controls.Components
{
    public sealed partial class VideoComponent
    {
        internal OhMyLockScreen.VideoSurface.VideoSurface Player { get; private set; } = null!;
        internal Image StaticFrameImage { get; private set; } = null!;
        internal Border PlaceholderBorder { get; private set; } = null!;
        internal TextBlock PlaceholderText { get; private set; } = null!;

        internal void SetTestSettings(OhMyLockScreen.Models.Scene.VideoComponentSettings settings) =>
            SetSettings(settings);

        private void InitializeComponent()
        {
            Player = new OhMyLockScreen.VideoSurface.VideoSurface { Visibility = Windows.UI.Xaml.Visibility.Collapsed };
            StaticFrameImage = new Image { Visibility = Windows.UI.Xaml.Visibility.Collapsed };
            PlaceholderText = new TextBlock { Text = "未选择视频" };
            PlaceholderBorder = new Border
            {
                Child = PlaceholderText,
                Visibility = Windows.UI.Xaml.Visibility.Collapsed
            };

            var root = new Grid { IsHitTestVisible = false };
            root.Children.Add(Player);
            root.Children.Add(StaticFrameImage);
            root.Children.Add(PlaceholderBorder);
            Content = root;
        }
    }

    public sealed class VideoSettingsControl : VideoSettingsControlBase
    {
    }
}
