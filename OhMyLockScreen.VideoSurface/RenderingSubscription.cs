using WinRT;

namespace OhMyLockScreen.VideoSurface;

/// <summary>在当前视图订阅帧事件。由所属 UI 线程释放。</summary>
internal sealed class RenderingSubscription : IDisposable
{
    private readonly EventRegistrationToken _token;
    private EventHandler<object>? _handler;

    internal RenderingSubscription(EventHandler<object> handler)
    {
        _handler = handler;
        _token = RenderingEvent.Subscribe(OnRendering);
    }

    // 同一帧内，前一个回调可能已撤销或替换本订阅。
    private void OnRendering(object? sender, object args) => _handler?.Invoke(sender, args);

    public void Dispose()
    {
        if (_handler == null) return;
        RenderingEvent.Unsubscribe(_token);
        _handler = null;
    }
}
