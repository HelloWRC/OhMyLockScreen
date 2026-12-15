using Windows.UI.Xaml;
using Windows.UI.Xaml.Input;

namespace OhMyLockScreen.Shared.Controls.Scene;

public sealed partial class ScenePresenter
{
    internal IObservable<TimeSpan?>? VideoIdleTimeout { get; set; }

    private UIElement? _videoInput;
    private IDisposable? _videoIdleSubscription;
    private TimeSpan? _videoIdleTimeout;
    private long _lastVideoActivity;

    private EventHandler? _videoIdleChanged;

    public event EventHandler? VideoIdleChanged
    {
        add
        {
            _videoIdleChanged += value;
            if (IsActive)
            {
                UpdateVideoIdleMonitoring();
            }
        }
        remove
        {
            _videoIdleChanged -= value;
            if (IsActive)
            {
                UpdateVideoIdleMonitoring();
            }
        }
    }

    private bool PlayVideoOnce => Scene?.Background.PlayOnce == true;
    public bool IsVideoIdle => _videoIdleTimeout is { } timeout
        && _parallaxClock.GetElapsedTime(_lastVideoActivity) >= timeout;

    private bool NeedsVideoIdleMonitoring =>
        (_backgroundPath != null && !PlayVideoOnce) || _videoIdleChanged != null;

    private void UpdateVideoIdleMonitoring()
    {
        if (VideoIdleTimeout == null || IsEditing || IsDismissing || !NeedsVideoIdleMonitoring)
        {
            StopVideoIdleMonitoring();
            return;
        }

        if (_videoIdleSubscription != null)
        {
            return;
        }

        _lastVideoActivity = _parallaxClock.GetTimestamp();
        _videoInput = ParallaxInputSurface ?? SceneRoot;
        var pointer = new PointerEventHandler(OnVideoPointerActivity);
        _videoInput.AddHandler(PointerMovedEvent, pointer, true);
        _videoInput.AddHandler(PointerPressedEvent, pointer, true);
        _videoInput.AddHandler(PointerReleasedEvent, pointer, true);
        _videoInput.AddHandler(PointerWheelChangedEvent, pointer, true);
        _videoInput.AddHandler(KeyDownEvent, new KeyEventHandler(OnVideoKeyActivity), true);

        var input = _videoInput;
        _videoIdleSubscription = VideoIdleTimeout.Subscribe(timeout => DispatchBackground(() =>
        {
            if (ReferenceEquals(input, _videoInput))
            {
                _videoIdleTimeout = timeout;
                TryRestartEndedVideo();
                _videoIdleChanged?.Invoke(this, EventArgs.Empty);
            }
        }));
    }

    private void StopVideoIdleMonitoring()
    {
        var hadSubscription = _videoIdleSubscription != null || _videoIdleTimeout != null;
        _videoIdleSubscription?.Dispose();
        _videoIdleSubscription = null;
        _videoIdleTimeout = null;
        if (_videoInput == null)
        {
            if (hadSubscription)
            {
                _videoIdleChanged?.Invoke(this, EventArgs.Empty);
            }

            return;
        }

        var pointer = new PointerEventHandler(OnVideoPointerActivity);
        _videoInput.RemoveHandler(PointerMovedEvent, pointer);
        _videoInput.RemoveHandler(PointerPressedEvent, pointer);
        _videoInput.RemoveHandler(PointerReleasedEvent, pointer);
        _videoInput.RemoveHandler(PointerWheelChangedEvent, pointer);
        _videoInput.RemoveHandler(KeyDownEvent, new KeyEventHandler(OnVideoKeyActivity));
        _videoInput = null;
        if (hadSubscription)
        {
            _videoIdleChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnVideoPointerActivity(object sender, PointerRoutedEventArgs args) => RecordVideoActivity();

    private void OnVideoKeyActivity(object sender, KeyRoutedEventArgs args) => RecordVideoActivity();

    private void RecordVideoActivity()
    {
        _lastVideoActivity = _parallaxClock.GetTimestamp();
        if (_backgroundEnded)
        {
            TryRestartEndedVideo();
        }

        _videoIdleChanged?.Invoke(this, EventArgs.Empty);
    }
}
