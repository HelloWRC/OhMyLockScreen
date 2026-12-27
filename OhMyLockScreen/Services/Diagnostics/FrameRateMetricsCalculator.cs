using System.Diagnostics;

namespace OhMyLockScreen.Services.Diagnostics;

/// <summary>帧率与帧时间流畅度分级。</summary>
public enum FrameRateSmoothness
{
    Idle,
    Smooth,
    Moderate,
    Poor
}

/// <summary>不可变的帧率与帧时间抖动统计快照。</summary>
public readonly record struct FrameRateSnapshot(
    double Fps,
    double FrameTimeMs,
    double JitterMs,
    FrameRateSmoothness Smoothness,
    FrameRateSmoothness FrameTimeSmoothness,
    int JitterLevel)
{
    public static FrameRateSnapshot Idle { get; } =
        new(0d, 0d, 0d, FrameRateSmoothness.Idle, FrameRateSmoothness.Idle, 0);
}

/// <summary>线程安全、无每帧堆分配的环形缓冲帧率与抖动统计器。</summary>
public sealed class FrameRateMetricsCalculator
{
    /// <summary>用于滑窗统计的时间范围。</summary>
    public static readonly TimeSpan WindowDuration = TimeSpan.FromSeconds(1);

    /// <summary>超过该时间未收到新帧时视为静止画面并归零。</summary>
    public static readonly TimeSpan IdleTimeout = TimeSpan.FromMilliseconds(500);

    // 1024 槽位足以容纳高达 ~1000 FPS 的 1 秒滑窗采样且无每帧堆分配。
    private const int Capacity = 1024;

    private static readonly long s_baseTimestamp = Stopwatch.GetTimestamp();

    private readonly Lock _sync = new();
    private readonly Func<TimeSpan> _clock;
    private readonly FrameSample[] _samples = new FrameSample[Capacity];

    private int _head;
    private int _count;

    public FrameRateMetricsCalculator(Func<TimeSpan>? clock = null)
    {
        _clock = clock ?? GetMonotonicTime;
    }

    internal TimeSpan Now => _clock();

    /// <summary>记录一帧来自 WGC 的合成时间戳。</summary>
    public void RecordFrame(TimeSpan systemRelativeTime)
    {
        lock (_sync)
        {
            TimeSpan now = _clock();
            if (_count > 0)
            {
                int lastIndex = (_head + _count - 1) & (Capacity - 1);
                FrameSample last = _samples[lastIndex];
                if (systemRelativeTime == last.SystemRelativeTime)
                {
                    return;
                }

                if (systemRelativeTime < last.SystemRelativeTime || now - last.ArrivalTime >= IdleTimeout)
                {
                    // 捕获重建或静止后重新起算，不把空闲期计入下一段动画。
                    _head = 0;
                    _count = 0;
                }
            }

            if (_count == Capacity)
            {
                _samples[_head] = new FrameSample(systemRelativeTime, now);
                _head = (_head + 1) & (Capacity - 1);
            }
            else
            {
                int writeIndex = (_head + _count) & (Capacity - 1);
                _samples[writeIndex] = new FrameSample(systemRelativeTime, now);
                _count++;
            }
        }
    }

    /// <summary>清空全部历史采样。</summary>
    public void Reset()
    {
        lock (_sync)
        {
            _head = 0;
            _count = 0;
        }
    }

    /// <summary>计算当前时刻的帧率、平均帧时间与抖动快照。</summary>
    public FrameRateSnapshot GetSnapshot()
    {
        lock (_sync)
        {
            if (_count < 2)
            {
                return FrameRateSnapshot.Idle;
            }

            TimeSpan now = _clock();
            int lastIndex = (_head + _count - 1) & (Capacity - 1);
            FrameSample last = _samples[lastIndex];
            TimeSpan sinceLastFrame = now - last.ArrivalTime;
            if (sinceLastFrame >= IdleTimeout)
            {
                return FrameRateSnapshot.Idle;
            }

            // 裁剪超出 1 秒滑窗的过期样本。
            TimeSpan arrivalCutoff = now - WindowDuration;
            while (_count > 0 && _samples[_head].ArrivalTime < arrivalCutoff)
            {
                _head = (_head + 1) & (Capacity - 1);
                _count--;
            }

            if (_count < 2)
            {
                return FrameRateSnapshot.Idle;
            }

            TimeSpan firstFrameTime = _samples[_head].SystemRelativeTime;
            double totalSpanMs = (last.SystemRelativeTime - firstFrameTime).TotalMilliseconds;

            if (!double.IsFinite(totalSpanMs) || totalSpanMs <= 0d)
            {
                return FrameRateSnapshot.Idle;
            }

            int intervalCount = _count - 1;
            double observedMeanMs = totalSpanMs / intervalCount;
            double waitingMs = sinceLastFrame.TotalMilliseconds;
            // 只在快照中估算已超期的未完成间隔，下一帧到达时自然换成真实合成间隔。
            bool overdue = waitingMs > observedMeanMs;
            if (overdue)
            {
                totalSpanMs += waitingMs;
                intervalCount++;
            }

            double meanFrameTimeMs = totalSpanMs / intervalCount;
            double fps = 1000d / meanFrameTimeMs;

            if (!double.IsFinite(fps) || fps <= 0d)
            {
                return FrameRateSnapshot.Idle;
            }

            double varianceSum = 0d;
            if (intervalCount >= 2)
            {
                TimeSpan previousTime = firstFrameTime;
                for (int i = 1; i < _count; i++)
                {
                    int index = (_head + i) & (Capacity - 1);
                    TimeSpan currentTime = _samples[index].SystemRelativeTime;
                    double deltaMs = (currentTime - previousTime).TotalMilliseconds;
                    double diff = deltaMs - meanFrameTimeMs;
                    varianceSum += diff * diff;
                    previousTime = currentTime;
                }

                if (overdue)
                {
                    double diff = waitingMs - meanFrameTimeMs;
                    varianceSum += diff * diff;
                }
            }

            double jitterMs = intervalCount >= 2
                ? Math.Sqrt(varianceSum / intervalCount)
                : 0d;

            // 高刷下即使已连续错过多帧，滑窗均值仍可能处于绿色区间。
            double gradingMs = waitingMs >= 2 * observedMeanMs ? waitingMs : meanFrameTimeMs;
            FrameRateSmoothness smoothness = ClassifySmoothness(1000d / gradingMs);
            FrameRateSmoothness frameTimeSmoothness = ClassifyFrameTimeSmoothness(gradingMs);
            int jitterLevel = MapJitterToLevel(jitterMs);

            return new FrameRateSnapshot(fps, meanFrameTimeMs, jitterMs, smoothness, frameTimeSmoothness, jitterLevel);
        }
    }

    internal static FrameRateSmoothness ClassifySmoothness(double fps)
    {
        if (!double.IsFinite(fps) || fps <= 0d)
        {
            return FrameRateSmoothness.Idle;
        }

        if (fps >= 55d)
        {
            return FrameRateSmoothness.Smooth;
        }

        if (fps >= 30d)
        {
            return FrameRateSmoothness.Moderate;
        }

        return FrameRateSmoothness.Poor;
    }

    internal static FrameRateSmoothness ClassifyFrameTimeSmoothness(double frameTimeMs)
    {
        if (!double.IsFinite(frameTimeMs) || frameTimeMs <= 0d)
        {
            return FrameRateSmoothness.Idle;
        }

        if (frameTimeMs <= 18.0d)
        {
            return FrameRateSmoothness.Smooth;
        }

        if (frameTimeMs <= 35.0d)
        {
            return FrameRateSmoothness.Moderate;
        }

        return FrameRateSmoothness.Poor;
    }

    internal static int MapJitterToLevel(double jitterMs)
    {
        if (!double.IsFinite(jitterMs) || jitterMs < 0.5d)
        {
            return 0;
        }

        if (jitterMs < 1.0d)
        {
            return 1;
        }

        if (jitterMs < 1.8d)
        {
            return 2;
        }

        if (jitterMs < 2.8d)
        {
            return 3;
        }

        if (jitterMs < 4.2d)
        {
            return 4;
        }

        if (jitterMs < 5.8d)
        {
            return 5;
        }

        if (jitterMs < 7.8d)
        {
            return 6;
        }

        if (jitterMs < 10.2d)
        {
            return 7;
        }

        if (jitterMs < 13.0d)
        {
            return 8;
        }

        if (jitterMs < 16.0d)
        {
            return 9;
        }

        return 10;
    }

    private static TimeSpan GetMonotonicTime() => Stopwatch.GetElapsedTime(s_baseTimestamp);

    private readonly record struct FrameSample(TimeSpan SystemRelativeTime, TimeSpan ArrivalTime);
}
