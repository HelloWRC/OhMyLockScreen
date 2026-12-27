using System.Numerics;
using OhMyLockScreen.Shared.Abstractions.Services.Sensors;
using OhMyLockScreen.Shared.Models.Sensors;

namespace OhMyLockScreen.Shared.Controls.Scene;

/// <summary>基于加速度计与固定初始姿态基准计算归一化视差偏移量。</summary>
internal sealed class AccelerometerParallaxOffsetSource : IParallaxOffsetSource
{
    private const float LowPassTimeConstantSeconds = 0.08f;
    private const float MaxDeltaTimeSeconds = 0.1f;
    private const float MinGravityMagnitude = 0.25f;
    private const float FullScaleTiltSin = 0.42261826f; // sin(25°)
    private const float DeadZoneSin = 0.008f;           // 约 0.46°，抑制静止传感器底噪
    private const float ChangeEpsilonSquared = 1e-6f;

    private readonly IAccelerometerService _service;
    private readonly Lock _sync = new();
    private IDisposable? _lease;
    private bool _subscribed;
    private bool _isAvailable;
    private bool _disposed;

    private bool _hasFilteredGravity;
    private Vector3 _filteredGravity;
    private DateTimeOffset _lastTimestamp;
    private bool _hasBaseline;
    private AccelerometerOrientation _baselineOrientation;
    private Vector3 _baselineRight;
    private Vector3 _baselineDown;
    private Vector2 _offset;

    public AccelerometerParallaxOffsetSource(IAccelerometerService service)
    {
        ArgumentNullException.ThrowIfNull(service);
        _service = service;
    }

    public bool IsAvailable
    {
        get
        {
            lock (_sync)
            {
                return _isAvailable;
            }
        }
    }

    public Vector2 Offset
    {
        get
        {
            lock (_sync)
            {
                return _offset;
            }
        }
    }

    public event EventHandler? OffsetChanged;

    public void SetActive(bool active)
    {
        if (active)
        {
            Start();
        }
        else
        {
            Stop();
        }
    }

    public void Reset()
    {
        bool changed;
        lock (_sync)
        {
            changed = _offset != Vector2.Zero;
            ResetStateLocked();
        }

        if (changed)
        {
            OffsetChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void Dispose()
    {
        IDisposable? lease;
        bool wasSubscribed;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            lease = _lease;
            _lease = null;
            wasSubscribed = _subscribed;
            _subscribed = false;
            _isAvailable = false;
            ResetStateLocked();
        }

        if (wasSubscribed)
        {
            _service.Changed -= OnReadingChanged;
        }

        lease?.Dispose();
    }

    private void Start()
    {
        lock (_sync)
        {
            if (_disposed || _subscribed)
            {
                return;
            }

            _subscribed = true;
            _isAvailable = false;
            ResetStateLocked();
        }

        _service.Changed += OnReadingChanged;
        IDisposable lease;
        try
        {
            lease = _service.Acquire();
        }
        catch
        {
            _service.Changed -= OnReadingChanged;
            lock (_sync)
            {
                _subscribed = false;
            }
            throw;
        }

        var releaseImmediately = false;
        lock (_sync)
        {
            if (_disposed || !_subscribed)
            {
                releaseImmediately = true;
            }
            else
            {
                _lease = lease;
            }
        }

        if (releaseImmediately)
        {
            lease.Dispose();
            return;
        }

        // 若共享服务已有其他订阅者并处于活跃状态，立即用当前快照建立固定初始姿态基准。
        var current = _service.State;
        if (current.IsAvailable)
        {
            ProcessSnapshot(current);
        }
    }

    private void Stop()
    {
        IDisposable? lease;
        bool wasSubscribed;
        bool changed;
        lock (_sync)
        {
            lease = _lease;
            _lease = null;
            wasSubscribed = _subscribed;
            _subscribed = false;
            changed = _isAvailable || _offset != Vector2.Zero;
            _isAvailable = false;
            ResetStateLocked();
        }

        if (wasSubscribed)
        {
            _service.Changed -= OnReadingChanged;
        }

        lease?.Dispose();

        if (changed)
        {
            OffsetChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnReadingChanged(object? sender, AccelerometerSnapshot snapshot)
    {
        ProcessSnapshot(snapshot);
    }

    private void ProcessSnapshot(AccelerometerSnapshot snapshot)
    {
        if (!snapshot.IsAvailable)
        {
            bool changed;
            lock (_sync)
            {
                changed = _isAvailable || _offset != Vector2.Zero;
                _isAvailable = false;
                ResetStateLocked();
            }

            if (changed)
            {
                OffsetChanged?.Invoke(this, EventArgs.Empty);
            }

            return;
        }

        var sample = snapshot.Acceleration;
        var magnitude = sample.Length();
        if (!float.IsFinite(magnitude) || magnitude < MinGravityMagnitude)
        {
            return;
        }

        var normalizedSample = sample / magnitude;
        var shouldNotify = false;

        lock (_sync)
        {
            if (_disposed || !_subscribed)
            {
                return;
            }

            var availabilityChanged = !_isAvailable;
            _isAvailable = true;

            var hadOffset = _offset != Vector2.Zero;
            if (_hasBaseline && snapshot.Orientation != _baselineOrientation)
            {
                // 实际显示方向变化（含 180° 翻转）导致读数坐标系切换时，丢弃旧滤波状态并用新坐标系首帧重建基准。
                ResetStateLocked();
            }

            if (!_hasFilteredGravity)
            {
                _filteredGravity = normalizedSample;
                _hasFilteredGravity = true;
                _lastTimestamp = snapshot.Timestamp;
            }
            else
            {
                var dt = ComputeDeltaSeconds(_lastTimestamp, snapshot.Timestamp);
                _lastTimestamp = snapshot.Timestamp;
                var alpha = 1f - MathF.Exp(-dt / LowPassTimeConstantSeconds);
                var blended = Vector3.Lerp(_filteredGravity, normalizedSample, alpha);
                var blendedLength = blended.Length();
                if (blendedLength > 1e-4f)
                {
                    _filteredGravity = blended / blendedLength;
                }
            }

            if (!_hasBaseline)
            {
                EstablishBaselineLocked(_filteredGravity, snapshot.Orientation);
                shouldNotify = availabilityChanged || hadOffset;
                _offset = Vector2.Zero;
            }
            else
            {
                // 将当前单位重力向量投影到以初始姿态为法向的屏幕切平面，兼顾立放与平放姿态且无万向节锁。
                var sinX = Vector3.Dot(_filteredGravity, _baselineRight);
                var sinY = Vector3.Dot(_filteredGravity, _baselineDown);
                var next = new Vector2(MapProjection(sinX), MapProjection(sinY));

                if (availabilityChanged
                    || Vector2.DistanceSquared(_offset, next) >= ChangeEpsilonSquared
                    || (next == Vector2.Zero && _offset != Vector2.Zero))
                {
                    _offset = next;
                    shouldNotify = true;
                }
            }
        }

        if (shouldNotify)
        {
            OffsetChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void EstablishBaselineLocked(Vector3 baselineGravity, AccelerometerOrientation orientation)
    {
        // 在正常立放/微仰/平放姿态下，屏幕右向 (1, 0, 0) 与重力近似正交；极端侧躺时退化到 +Z。
        var right = Vector3.UnitX - Vector3.Dot(Vector3.UnitX, baselineGravity) * baselineGravity;
        if (right.LengthSquared() < 1e-4f)
        {
            right = Vector3.UnitZ - Vector3.Dot(Vector3.UnitZ, baselineGravity) * baselineGravity;
        }

        _baselineRight = Vector3.Normalize(right);
        _baselineDown = Vector3.Normalize(Vector3.Cross(baselineGravity, _baselineRight));
        _baselineOrientation = orientation;
        _hasBaseline = true;
    }

    private void ResetStateLocked()
    {
        _hasFilteredGravity = false;
        _filteredGravity = Vector3.Zero;
        _lastTimestamp = default;
        _hasBaseline = false;
        _baselineOrientation = AccelerometerOrientation.None;
        _baselineRight = Vector3.Zero;
        _baselineDown = Vector3.Zero;
        _offset = Vector2.Zero;
    }

    private static float ComputeDeltaSeconds(DateTimeOffset previous, DateTimeOffset current)
    {
        if (previous == default || current == default)
        {
            return 0.016f;
        }

        var dt = (float)(current - previous).TotalSeconds;
        if (!float.IsFinite(dt) || dt <= 0f)
        {
            return 0.016f;
        }

        return Math.Clamp(dt, 0.001f, MaxDeltaTimeSeconds);
    }

    private static float MapProjection(float projection)
    {
        var abs = MathF.Abs(projection);
        if (abs <= DeadZoneSin)
        {
            return 0f;
        }

        var adjusted = MathF.CopySign(abs - DeadZoneSin, projection);
        return Math.Clamp(MathF.Tanh(adjusted / FullScaleTiltSin), -1f, 1f);
    }
}
