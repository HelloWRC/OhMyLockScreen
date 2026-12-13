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

    private bool PlayVideoOnce => Scene?.Background.PlayOnce == true;
    private bool IsVideoIdle => _videoIdleTimeout is { } timeout
        && _parallaxClock.GetElapsedTime(_lastVideoActivity) >= timeout;

    private void UpdateVideoIdleMonitoring()
    {
        if (VideoIdleTimeout == null || IsEditing || IsDismissing || PlayVideoOnce)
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

        var view = _videoView;
        _videoIdleSubscription = VideoIdleTimeout.Subscribe(timeout => DispatchBackground(() =>
        {
            if (ReferenceEquals(view, _videoView) && _videoInput != null)
            {
                _videoIdleTimeout = timeout;
                UpdateBackgroundCrop();
                TryRestartEndedVideo();
            }
        }));
    }

    private void StopVideoIdleMonitoring()
    {
        _videoIdleSubscription?.Dispose();
        _videoIdleSubscription = null;
        _videoIdleTimeout = null;
        if (_videoInput == null)
        {
            return;
        }

        var pointer = new PointerEventHandler(OnVideoPointerActivity);
        _videoInput.RemoveHandler(PointerMovedEvent, pointer);
        _videoInput.RemoveHandler(PointerPressedEvent, pointer);
        _videoInput.RemoveHandler(PointerReleasedEvent, pointer);
        _videoInput.RemoveHandler(PointerWheelChangedEvent, pointer);
        _videoInput.RemoveHandler(KeyDownEvent, new KeyEventHandler(OnVideoKeyActivity));
        _videoInput = null;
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
    }
}
