using Microsoft.Extensions.DependencyInjection;
using OhMyLockScreen.VideoSurface;

namespace OhMyLockScreen.Services.Scripting.Drivers;

/// <summary>每个视图共用一次渲染订阅。场景只在有待提交的变化或连续动画时请求下一帧。</summary>
internal sealed class JsDriverFrameClock(IServiceProvider services)
{
    private readonly HashSet<JsDriverSession> _clients = [];
    private HashSet<JsDriverSession> _requested = [];
    private HashSet<JsDriverSession> _batch = [];
    private RenderingSubscription? _rendering;
    private IDisposable? _policy;
    private volatile int _limit;
    private int _previousLimit;
    private double _nextFrame;

    public TimeProvider Time { get; } = services.GetService<TimeProvider>() ?? TimeProvider.System;

    public void Request(JsDriverSession session)
    {
        _clients.Add(session);
        _policy ??= JsDriverFrameRatePolicy.Observe(services).Subscribe(limit => _limit = limit);
        _requested.Add(session);
        _rendering ??= new RenderingSubscription(OnRendering);
    }

    public void Cancel(JsDriverSession session, bool releasePolicy)
    {
        _requested.Remove(session);
        if (releasePolicy && _clients.Remove(session) && _clients.Count == 0)
        {
            _policy?.Dispose();
            _policy = null;
        }
        StopIfIdle();
    }

    private void StopIfIdle()
    {
        if (_requested.Count == 0 && _batch.Count == 0)
        {
            _rendering?.Dispose();
            _rendering = null;
        }
    }

    private void OnRendering(object? sender, object args)
    {
        var now = Time.GetTimestamp();
        var limit = _limit;
        if (limit > 0)
        {
            var interval = (double)Time.TimestampFrequency / limit;
            // 沿用目标时刻以保留非整除刷新率的余量。长时间停顿后跳过错过的帧。
            if (limit != _previousLimit || now >= _nextFrame + interval)
            {
                _nextFrame = now;
            }
            else if (now + Time.TimestampFrequency * 0.0005 < _nextFrame)
            {
                return;
            }
            _nextFrame += interval;
        }
        _previousLimit = limit;

        var unixMilliseconds = Time.GetUtcNow().ToUnixTimeMilliseconds();
        (_requested, _batch) = (_batch, _requested);
        try
        {
            // 属性写回可能使另一个场景收到通知，先确定本帧的全部工作。
            foreach (var session in _batch)
            {
                session.PrepareFrame();
            }
            foreach (var session in _batch)
            {
                session.Submit(now, unixMilliseconds);
            }
        }
        finally
        {
            _batch.Clear();
            StopIfIdle();
        }
    }
}
