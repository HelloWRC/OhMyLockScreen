
using OhMyLockScreen.Core.Models.Audio;
namespace OhMyLockScreen.Services.WebView;

/// <summary>直接基于 IAudioSpectrumService 的单边功率谱生成 Wallpaper Engine 规范的线性幅值 128 元素音频数组。</summary>
public sealed class WallpaperEngineAudioAdapter
{
    public const int ChannelBandCount = 64;
    public const int TotalBandCount = ChannelBandCount * 2;

    private const double MinFrequencyHz = 40.0;
    private const double MaxFrequencyHz = 16000.0;
    // Hann 窗的等效噪声带宽（ENBW）约为 1.5 个 FFT bin，用于将频带积分功率还原为一致的线性幅值标度。
    private const double HannNoiseBandwidthBins = 1.5;
    // 64 频段细分后单频段线性幅值按 1/sqrt(N) 缩小；叠加高频自然滚降权重补偿以对齐 Wallpaper Engine 视觉动态范围。
    private const double BaseLinearGain = 3.5;
    private const double FrequencyTiltExponent = 0.25;
    private const double MaxOutputLevel = 2.0;
    private const double AttackTimeSeconds = 0.02;
    private const double ReleaseTimeSeconds = 0.08;
    private const double SilenceFloor = 0.0001;
    private static readonly TimeSpan SnapshotMaxAge = TimeSpan.FromMilliseconds(150);

    private readonly double[] _levels = new double[ChannelBandCount];

    public bool HasSignal => _levels.Any(level => level > 0);

    public void Reset() => Array.Clear(_levels);

    public double[] BuildAudioArray(AudioSpectrumSnapshot snapshot, TimeSpan elapsed, DateTimeOffset now) =>
        BuildBands(snapshot, elapsed, now, mirror: true);

    internal double[] BuildBands(AudioSpectrumSnapshot snapshot, TimeSpan elapsed, DateTimeOffset now, bool mirror)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var powers = snapshot.Power.Span;
        var valid = snapshot.IsAvailable
            && snapshot.SampleRate > 0
            && powers.Length > 1
            && now - snapshot.Timestamp < SnapshotMaxAge;

        var maxFrequency = Math.Min(MaxFrequencyHz, snapshot.SampleRate / 2.0);
        var binWidth = snapshot.SampleRate / (double)Math.Max(1, (powers.Length - 1) * 2);
        var seconds = Math.Clamp(elapsed.TotalSeconds, 0.0, 1.0);
        var attackFactor = seconds > 0 ? 1.0 - Math.Exp(-seconds / AttackTimeSeconds) : 1.0;
        var releaseFactor = seconds > 0 ? 1.0 - Math.Exp(-seconds / ReleaseTimeSeconds) : 1.0;

        var audioArray = new double[mirror ? TotalBandCount : ChannelBandCount];
        for (var band = 0; band < ChannelBandCount; band++)
        {
            var target = 0.0;
            if (valid && maxFrequency > MinFrequencyHz && binWidth > 0)
            {
                var lower = MinFrequencyHz * Math.Pow(maxFrequency / MinFrequencyHz, band / (double)ChannelBandCount);
                var upper = MinFrequencyHz * Math.Pow(maxFrequency / MinFrequencyHz, (band + 1.0) / ChannelBandCount);
                var bandPower = IntegrateBandPower(powers, lower / binWidth, upper / binWidth);
                if (bandPower > 0 && double.IsFinite(bandPower))
                {
                    var centerFrequency = Math.Sqrt(lower * upper);
                    var frequencyWeight = Math.Pow(centerFrequency / MinFrequencyHz, FrequencyTiltExponent);
                    target = Math.Min(MaxOutputLevel, Math.Sqrt(bandPower) * BaseLinearGain * frequencyWeight);
                }
            }

            var factor = target > _levels[band] ? attackFactor : releaseFactor;
            _levels[band] += (target - _levels[band]) * factor;
            if (!double.IsFinite(_levels[band]) || _levels[band] < SilenceFloor)
            {
                _levels[band] = 0.0;
            }

            var value = Math.Round(_levels[band], 5, MidpointRounding.AwayFromZero);
            audioArray[band] = value;
            if (mirror)
            {
                audioArray[ChannelBandCount + band] = value;
            }
        }

        return audioArray;
    }

    private static double IntegrateBandPower(ReadOnlySpan<float> powers, double rawLowBin, double rawHighBin)
    {
        var maxIndex = powers.Length - 1;
        var low = Math.Clamp(rawLowBin, 1.0, maxIndex);
        var high = Math.Clamp(rawHighBin, low, maxIndex);
        var width = high - low;

        if (width < 1.0)
        {
            // 窄低频段在相邻 bin 之间线性插值，避免整数取整造成的相邻频段锯齿跳变。
            var center = (low + high) * 0.5;
            var left = (int)Math.Floor(center);
            var right = Math.Min(left + 1, maxIndex);
            var frac = center - left;
            var p0 = SanitizePower(powers[left]);
            var p1 = SanitizePower(powers[right]);
            return p0 + (p1 - p0) * frac;
        }

        var sum = 0.0;
        var firstBin = (int)Math.Floor(low);
        var lastBin = (int)Math.Ceiling(high);
        if (lastBin > maxIndex)
        {
            lastBin = maxIndex;
        }

        for (var bin = firstBin; bin <= lastBin; bin++)
        {
            var binStart = Math.Max(low, bin - 0.5);
            var binEnd = Math.Min(high, bin + 0.5);
            var overlap = binEnd - binStart;
            if (overlap > 0)
            {
                sum += SanitizePower(powers[bin]) * overlap;
            }
        }

        var enbw = Math.Min(HannNoiseBandwidthBins, Math.Max(1.0, width));
        return sum / enbw;
    }

    private static double SanitizePower(float value) =>
        float.IsFinite(value) && value > 0f ? value : 0.0;
}
