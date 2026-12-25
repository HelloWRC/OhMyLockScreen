using SharpDX;
using SharpDX.DXGI;
using Windows.Graphics.Display;
using Windows.Graphics.Imaging;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace OhMyLockScreen.VideoSurface;

public sealed partial class VideoSurface : UserControl
{
    private readonly VideoPlaybackClock _privateClock = new();
    private readonly object _voice = new();
    private VideoPlaybackClock _clock;
    private string? _source;
    private string? _voiceKey;
    private FrameQueue? _queue;
    private VideoRenderer? _renderer;
    private VideoFrame? _current;
    private VideoAudio? _audio;
    private DisplayInformation? _display;
    private XamlRoot? _root;
    private double _rootScale;
    private Window? _window;
    private bool _muted = true;
    private bool _looping = true;
    private bool _software;
    private int _hardwareRecoveryAttempts;
    private int _softwareRecoveryAttempts;
    private bool _startOnReady;
    private bool _opened;
    private WinRT.EventRegistrationToken? _renderingToken;
    private Action? _clockChanged;
    private bool _loaded;
    private bool _resizing;
    private long _revision;
    private long _presented;
    private long? _cycle;
    private Stretch _stretch = Stretch.UniformToFill;
    private TaskCompletionSource? _seek;

    public VideoSurface()
    {
        _clock = _privateClock;
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public event EventHandler? Opened;
    public event EventHandler? Ended;
    public event EventHandler<VideoLoopEventArgs>? LoopBoundary;
    public event EventHandler<Exception>? Failed;
    public event EventHandler? SoftwareRenderingChanged;

    public string? Source
    {
        get => _source;
        set
        {
            if (value == _source)
            {
                return;
            }

            Close();
            if (string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            _source = value;
            var name = Path.GetFileName(value);
            _voiceKey = name.Length == 64 && name.All(char.IsAsciiHexDigit) ? name : Path.GetFullPath(value);
            State = VideoPlaybackState.Opening;
            Open();
        }
    }

    public VideoPlaybackClock Clock
    {
        get => _clock;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (_clock == value)
            {
                return;
            }

            StopAudio();
            _clock.Changed -= _clockChanged;
            _clock = value;
            _clock.Changed += _clockChanged;
            _startOnReady = false;
            if (_queue != null)
            {
                _seek?.TrySetCanceled();
                Reposition();
            }
        }
    }

    public void UsePrivateClock()
    {
        if (_clock == _privateClock)
        {
            return;
        }

        var position = _queue != null ? Position : TimeSpan.Zero;
        StopAudio();
        _clock.Changed -= _clockChanged;
        _privateClock.Pause();
        _privateClock.Seek(position);
        _clock = _privateClock;
        _clock.Changed += _clockChanged;
        _startOnReady = false;
        if (_queue != null)
        {
            _seek?.TrySetCanceled();
            Reposition();
        }
    }

    public void Resync()
    {
        if (_queue == null || State == VideoPlaybackState.Failed)
        {
            return;
        }

        _seek?.TrySetCanceled();
        Reposition();
    }

    public bool IsLooping
    {
        get => _looping;
        set
        {
            if (_looping == value)
            {
                return;
            }

            _looping = value;
            StopAudio();
        }
    }

    public bool IsMuted
    {
        get => _muted;
        set
        {
            _muted = value;
            if (value)
            {
                StopAudio();
            }
        }
    }

    public Stretch Stretch
    {
        get => _stretch;
        set
        {
            _stretch = value;
            Resize();
        }
    }

    public TimeSpan Duration => TimeSpan.FromTicks(_queue?.Duration ?? 0);
    public TimeSpan Position
    {
        get
        {
            var duration = Duration;
            var time = Clock.Position;
            if (State == VideoPlaybackState.Ended)
            {
                return duration;
            }

            return duration > TimeSpan.Zero ? TimeSpan.FromTicks(time.Ticks % duration.Ticks) : time;
        }
    }
    public VideoPlaybackState State { get; private set; }
    public bool IsSoftwareRendering { get; private set; }
    internal VideoAudio? Audio => _audio;
    public VideoPlaybackStatistics Statistics => new(_current?.Hardware == true, _presented, _queue?.Dropped ?? 0,
        _queue?.Count ?? 0, _current == null ? default : Clock.Position - TimeSpan.FromTicks(_current.Time));

    public void Play()
    {
        if (State == VideoPlaybackState.Ended)
        {
            if (_clock == _privateClock)
            {
                _clock.Seek(TimeSpan.Zero);
            }

            Reposition();
        }
        if (!_opened && _clock == _privateClock)
        {
            _startOnReady = true;
        }
        else
        {
            _clock.Play();
        }

        _queue?.Pause(false);
        Listen(true);
    }

    public void Pause()
    {
        _startOnReady = false;
        _clock.Pause();
        _queue?.Pause(true);
        StopAudio();
        if (_opened && State != VideoPlaybackState.Ended)
        {
            State = VideoPlaybackState.Paused;
        }
    }

    public void Trim() => _renderer?.Trim();

    public Task SeekAsync(TimeSpan position)
    {
        if (_source == null || State == VideoPlaybackState.Failed)
        {
            throw new InvalidOperationException("未打开视频。");
        }

        _clock.Seek(position);
        _seek?.TrySetCanceled();
        _seek = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Reposition();
        return _seek.Task;
    }

    private void Reposition()
    {
        StopAudio();
        var clock = _clock.Snapshot();
        _revision = clock.Revision;
        _cycle = null;
        _queue?.Seek(clock.Time);
        State = VideoPlaybackState.Buffering;
        Listen(true);
    }

    public async Task<SoftwareBitmap?> CaptureFrameAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_current == null)
        {
            return null;
        }

        using var frame = _current.Retain();
        return await Task.Run(frame.Capture, cancellationToken).ConfigureAwait(false);
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        Open();
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        if (IsLoaded || !_loaded)
        {
            return;
        }

        _loaded = false;
        _software = false;
        _hardwareRecoveryAttempts = 0;
        _softwareRecoveryAttempts = 0;
        if (_privateClock.IsPlaying)
        {
            _startOnReady = true;
            _privateClock.Pause();
        }
        Release();
        SetSoftwareRendering(false);
    }

    private void VisibilityChanged(object sender, VisibilityChangedEventArgs args)
    {
        if (!args.Visible)
        {
            StopAudio();
        }
    }

    private void WindowClosed(object sender, CoreWindowEventArgs args) => Close();

    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.18362")]
    private void OnRootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        if (_rootScale == sender.RasterizationScale) return;
        _rootScale = sender.RasterizationScale;
        Resize();
    }

    private void DpiChanged(DisplayInformation sender, object args) => Resize();
    private void OnSizeChanged(object sender, SizeChangedEventArgs args) => Resize();

    private void Resize()
    {
        if (!_loaded || _source == null || _resizing || Panel.ActualWidth <= 0 || Panel.ActualHeight <= 0)
        {
            return;
        }

        if (_renderer == null)
        {
            Open();
            return;
        }
        try
        {
            _resizing = true;
            _renderer.Resize(Panel.ActualWidth, Panel.ActualHeight, _root != null ? _rootScale : _display!.RawPixelsPerViewPixel);
            if (_current != null)
            {
                _renderer.Draw(_current, _stretch);
            }
        }
        catch (Exception error)
        {
            Recover(error);
        }
        finally
        {
            _resizing = false;
        }
    }

    private void Open()
    {
        if (!_loaded || _source == null || _queue != null || State == VideoPlaybackState.Failed ||
            Panel.ActualWidth <= 0 || Panel.ActualHeight <= 0)
        {
            return;
        }

        try
        {
            _window = Window.Current;
            _window.VisibilityChanged += VisibilityChanged;
            _window.Closed += WindowClosed;
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362) && XamlRoot is { } root)
            {
                _root = root;
                _rootScale = root.RasterizationScale;
                root.Changed += OnRootChanged;
            }
            else
            {
                _display = DisplayInformation.GetForCurrentView();
                _display.DpiChanged += DpiChanged;
            }
            _renderer = new VideoRenderer(_software);
            _renderer.Resize(Panel.ActualWidth, Panel.ActualHeight, _root != null ? _rootScale : _display!.RawPixelsPerViewPixel);
            using var panel = ComObject.As<ISwapChainPanelNative>(Panel);
            panel.SwapChain = _renderer.Chain;
            var clock = _clock.Snapshot();
            _revision = clock.Revision;
            _queue = new FrameQueue(_source, _renderer.DecoderDevice, clock.Time);
            State = VideoPlaybackState.Opening;
            var dispatcher = Dispatcher;
            _clockChanged = () => OnClockChanged(dispatcher);
            _clock.Changed += _clockChanged;
            Listen(true);
            SetSoftwareRendering(_renderer.IsSoftwareRenderer || _renderer.DecoderDevice == 0);
        }
        catch (Exception error)
        {
            Recover(error);
        }
    }

    private async void OnClockChanged(CoreDispatcher dispatcher)
    {
        try
        {
            if (dispatcher.HasThreadAccess)
            {
                Listen(true);
            }
            else
            {
                await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => Listen(true));
            }
        }
        catch (Exception error)
        {
            System.Diagnostics.Debug.WriteLine($"无法唤醒视频视图：{error.Message}");
        }
    }

    private void Listen(bool active)
    {
        if (active)
        {
            if (_queue != null)
            {
                _renderingToken ??= RenderingEvent.Subscribe(Render);
            }
        }
        else if (_renderingToken is { } token)
        {
            RenderingEvent.Unsubscribe(token);
            _renderingToken = null;
        }
    }

    private void Render(object? sender, object args)
    {
        var queue = _queue;
        if (queue == null)
        {
            return;
        }

        try
        {
            var clock = _clock.Snapshot();
            if (clock.Revision != _revision)
            {
                _seek?.TrySetCanceled();
                Reposition();
            }
            if (State == VideoPlaybackState.Ended)
            {
                Listen(false);
                return;
            }
            if (!clock.Playing && _cycle.HasValue && !_startOnReady)
            {
                queue.Pause(true);
                StopAudio();
                State = VideoPlaybackState.Paused;
                Listen(false);
                return;
            }

            queue.Pause(false);
            var next = queue.Take(clock.Time, _cycle, out bool boundary);
            if (boundary)
            {
                var loop = new VideoLoopEventArgs { Cancel = !IsLooping };
                LoopBoundary?.Invoke(this, loop);
                if (queue != _queue)
                {
                    return;
                }

                if (loop.Cancel || !IsLooping)
                {
                    if (_clock == _privateClock)
                    {
                        _clock.Pause();
                    }

                    queue.Pause(true);
                    StopAudio();
                    State = VideoPlaybackState.Ended;
                    Listen(false);
                    Ended?.Invoke(this, EventArgs.Empty);
                    return;
                }
                next = queue.Take(clock.Time, null, out _);
            }
            if (next != null)
            {
                try
                {
                    _renderer!.Draw(next, _stretch);
                }
                catch
                {
                    next.Dispose();
                    throw;
                }
                _current?.Dispose();
                _current = next;
                _cycle = next.CycleStart;
                _presented++;
                _hardwareRecoveryAttempts = 0;
                _softwareRecoveryAttempts = 0;
                SetSoftwareRendering(_renderer!.IsSoftwareRenderer || !next.Hardware);
                if (_startOnReady)
                {
                    _startOnReady = false;
                    _clock.Play();
                }
                _seek?.TrySetResult();
                _seek = null;
                State = _clock.IsPlaying ? VideoPlaybackState.Playing : VideoPlaybackState.Paused;
                if (!_opened)
                {
                    _opened = true;
                    Opened?.Invoke(this, EventArgs.Empty);
                }
            }
            else if (queue.Count == 0)
            {
                State = VideoPlaybackState.Buffering;
            }

            var visible = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362) && _root != null
                ? _root.IsHostVisible : _window?.Visible == true;
            if (_queue == queue && _opened && !_muted && visible && _clock.IsPlaying &&
                queue.HasAudio && _audio == null && _clock.AcquireVoice(_voiceKey!, _voice))
            {
                _audio = new VideoAudio(_clock, _source!, queue.Duration, IsLooping);
            }
        }
        catch (Exception error)
        {
            Recover(error);
        }
    }

    internal static bool IsDeviceLost(Exception error) =>
        error is SharpDXException dx && dx.ResultCode.Code is
            unchecked((int)0x887A0005) or // DXGI_ERROR_DEVICE_REMOVED
            unchecked((int)0x887A0006) or // DXGI_ERROR_DEVICE_HUNG
            unchecked((int)0x887A0007) or // DXGI_ERROR_DEVICE_RESET
            unchecked((int)0x887A0020) or // DXGI_ERROR_DRIVER_INTERNAL_ERROR
            unchecked((int)0x887A0028);   // DXGI_ERROR_SESSION_DISCONNECTED

    private void Recover(Exception error)
    {
        bool deviceLost = IsDeviceLost(error);
        bool retryHardware = !_software && deviceLost && _hardwareRecoveryAttempts == 0;
        bool retrySameSoftware = _software && deviceLost && _softwareRecoveryAttempts == 0;
        bool retrySoftware = !_software && !retryHardware && (error is SharpDXException or NotSupportedException);
        Release();
        if (retryHardware)
        {
            _hardwareRecoveryAttempts++;
            Open();
            return;
        }
        if (retrySameSoftware)
        {
            _softwareRecoveryAttempts++;
            Open();
            return;
        }
        if (retrySoftware)
        {
            _software = true;
            _softwareRecoveryAttempts = 0;
            Open();
            return;
        }
        State = VideoPlaybackState.Failed;
        SetSoftwareRendering(false);
        Failed?.Invoke(this, error);
    }

    private void SetSoftwareRendering(bool active)
    {
        if (IsSoftwareRendering == active)
        {
            return;
        }

        IsSoftwareRendering = active;
        SoftwareRenderingChanged?.Invoke(this, EventArgs.Empty);
    }

    private void StopAudio()
    {
        if (_audio == null)
        {
            return;
        }

        _audio.Dispose();
        _audio = null;
        _clock.ReleaseVoice(_voiceKey!, _voice);
    }

    private void Release()
    {
        if (_window != null)
        {
            _window.VisibilityChanged -= VisibilityChanged;
            _window.Closed -= WindowClosed;
            _window = null;
        }
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362) && _root != null)
        {
            _root.Changed -= OnRootChanged;
            _root = null;
        }
        if (_display != null)
        {
            _display.DpiChanged -= DpiChanged;
            _display = null;
        }
        Listen(false);
        _clock.Changed -= _clockChanged;
        _clockChanged = null;
        _seek?.TrySetCanceled();
        _seek = null;
        StopAudio();
        _queue?.Dispose();
        _queue = null;
        _current?.Dispose();
        _current = null;
        _cycle = null;
        _opened = false;
        if (_renderer != null)
        {
            try
            {
                using var panel = ComObject.As<ISwapChainPanelNative>(Panel);
                panel.SwapChain = null;
            }
            finally
            {
                _renderer.Dispose();
                _renderer = null;
            }
        }
    }

    public void Close()
    {
        Release();
        _source = null;
        _voiceKey = null;
        _presented = 0;
        _startOnReady = false;
        _software = false;
        _hardwareRecoveryAttempts = 0;
        _softwareRecoveryAttempts = 0;
        _privateClock.Pause();
        _privateClock.Seek(TimeSpan.Zero);
        State = VideoPlaybackState.Closed;
        SetSoftwareRendering(false);
    }
}
