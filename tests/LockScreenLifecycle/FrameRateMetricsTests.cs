using OhMyLockScreen.Controls.UI;
using OhMyLockScreen.Services.Diagnostics;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

internal static class FrameRateMetricsTests
{
    internal static void Run(Action<string, Action> run)
    {
        run("FrameRateMetricsCalculator reports Idle before frames and for a single isolated frame", () =>
        {
            var now = TimeSpan.Zero;
            var calculator = new FrameRateMetricsCalculator(() => now);

            var initial = calculator.GetSnapshot();
            Check(initial == FrameRateSnapshot.Idle, "Initial snapshot should be Idle.");

            // 静止画面启动捕获时 WGC 往往会送出 1 帧初始画面，不应误报 1 fps 红色卡顿。
            calculator.RecordFrame(TimeSpan.FromSeconds(10));
            now = TimeSpan.FromMilliseconds(100);
            var single = calculator.GetSnapshot();
            Check(single == FrameRateSnapshot.Idle, "Single isolated frame should remain Idle.");
        });

        run("FrameRateMetricsCalculator computes steady 60 fps, 144 fps, moderate and poor rates with independent frame-time smoothness", () =>
        {
            var now = TimeSpan.Zero;
            var calculator = new FrameRateMetricsCalculator(() => now);

            // 60 fps（16.6667ms 间隔 <= 18ms -> Smooth / Smooth）
            RecordSteadyFrames(calculator, ref now, frameCount: 61, intervalMs: 1000d / 60d);
            var smooth60 = calculator.GetSnapshot();
            Check(Math.Abs(smooth60.Fps - 60d) < 0.5d, $"Expected ~60 fps, got {smooth60.Fps}.");
            Check(Math.Abs(smooth60.FrameTimeMs - 16.667d) < 0.2d, $"Expected ~16.67 ms, got {smooth60.FrameTimeMs}.");
            Check(smooth60.JitterMs < 0.1d, $"Expected ~0 ms jitter, got {smooth60.JitterMs}.");
            Check(smooth60.Smoothness == FrameRateSmoothness.Smooth, "60 fps should be Smooth.");
            Check(smooth60.FrameTimeSmoothness == FrameRateSmoothness.Smooth, "16.67 ms should be Smooth.");
            Check(smooth60.JitterLevel == 0, "Steady 60 fps should light 0 jitter blocks.");

            // 144 fps（6.9444ms 间隔）
            calculator.Reset();
            RecordSteadyFrames(calculator, ref now, frameCount: 145, intervalMs: 1000d / 144d);
            var smooth144 = calculator.GetSnapshot();
            Check(Math.Abs(smooth144.Fps - 144d) < 1.0d, $"Expected ~144 fps, got {smooth144.Fps}.");
            Check(Math.Abs(smooth144.FrameTimeMs - 6.944d) < 0.1d, $"Expected ~6.94 ms, got {smooth144.FrameTimeMs}.");
            Check(smooth144.Smoothness == FrameRateSmoothness.Smooth
                && smooth144.FrameTimeSmoothness == FrameRateSmoothness.Smooth,
                "144 fps / 6.94 ms should be Smooth for both pills.");

            // 45 fps（22.22 ms -> Moderate / Moderate）
            calculator.Reset();
            RecordSteadyFrames(calculator, ref now, frameCount: 46, intervalMs: 1000d / 45d);
            var moderate = calculator.GetSnapshot();
            Check(Math.Abs(moderate.Fps - 45d) < 0.5d, $"Expected ~45 fps, got {moderate.Fps}.");
            Check(moderate.Smoothness == FrameRateSmoothness.Moderate, "45 fps should be Moderate.");
            Check(moderate.FrameTimeSmoothness == FrameRateSmoothness.Moderate, "22.22 ms should be Moderate.");

            // 20 fps（50 ms > 35ms -> Poor / Poor）
            calculator.Reset();
            RecordSteadyFrames(calculator, ref now, frameCount: 21, intervalMs: 50d);
            var poor = calculator.GetSnapshot();
            Check(Math.Abs(poor.Fps - 20d) < 0.5d, $"Expected ~20 fps, got {poor.Fps}.");
            Check(poor.Smoothness == FrameRateSmoothness.Poor, "20 fps should be Poor.");
            Check(poor.FrameTimeSmoothness == FrameRateSmoothness.Poor, "50 ms should be Poor.");

            // 边界值核对（帧时间 <= 18ms Smooth，<= 35ms Moderate，> 35ms Poor）
            Check(FrameRateMetricsCalculator.ClassifyFrameTimeSmoothness(18.0d) == FrameRateSmoothness.Smooth,
                "18.0 ms should classify as Smooth.");
            Check(FrameRateMetricsCalculator.ClassifyFrameTimeSmoothness(35.0d) == FrameRateSmoothness.Moderate,
                "35.0 ms should classify as Moderate.");
            Check(FrameRateMetricsCalculator.ClassifyFrameTimeSmoothness(35.1d) == FrameRateSmoothness.Poor,
                "35.1 ms should classify as Poor.");
        });

        run("FrameRateMetricsCalculator accounts for an ongoing stall until idle and restarts cleanly", () =>
        {
            var now = TimeSpan.Zero;
            var calculator = new FrameRateMetricsCalculator(() => now);
            RecordSteadyFrames(calculator, ref now, frameCount: 61, intervalMs: 1000d / 60d);
            var lastTimestamp = TimeSpan.FromSeconds(10) + now;
            var steady = calculator.GetSnapshot();

            now += TimeSpan.FromMilliseconds(15);
            Check(calculator.GetSnapshot() == steady, "Normal waiting time must not change the measured cadence.");

            now += TimeSpan.FromMilliseconds(385);
            calculator.RecordFrame(lastTimestamp);
            var stalled = calculator.GetSnapshot();
            Check(stalled.Fps is > 35 and < 38 && stalled.FrameTimeMs is > 26 and < 29,
                $"A 400 ms stall should reduce the rolling rate to about 36–37 fps, got {stalled}.");
            Check(stalled.Smoothness == FrameRateSmoothness.Poor
                && stalled.FrameTimeSmoothness == FrameRateSmoothness.Poor && stalled.JitterLevel == 10,
                "A duplicate timestamp must not hide the stall or reset the idle timeout.");

            now += TimeSpan.FromMilliseconds(100);
            Check(calculator.GetSnapshot() == FrameRateSnapshot.Idle, "The counter should be idle at 500 ms.");
            calculator.RecordFrame(lastTimestamp + TimeSpan.FromMilliseconds(500));
            Check(calculator.GetSnapshot() == FrameRateSnapshot.Idle, "Resume should start a new sample window.");
            now += TimeSpan.FromMilliseconds(10);
            calculator.RecordFrame(lastTimestamp + TimeSpan.FromMilliseconds(510));
            var resumed = calculator.GetSnapshot();
            Check(resumed.Fps == 100 && resumed.JitterMs == 0, "Idle time leaked into the new animation.");
        });

        run("FrameRateMetricsCalculator replaces a pending interval with the measured frame gap exactly once", () =>
        {
            var now = TimeSpan.Zero;
            var calculator = new FrameRateMetricsCalculator(() => now);
            calculator.RecordFrame(now);
            now += TimeSpan.FromMilliseconds(10);
            calculator.RecordFrame(now);
            now += TimeSpan.FromMilliseconds(390);
            var pending = calculator.GetSnapshot();
            Check(pending.Fps == 5 && pending.FrameTimeMs == 200 && pending.JitterMs == 190,
                $"Two frames followed by a stall should include one pending interval, got {pending}.");
            Check(calculator.GetSnapshot() == pending, "Reading a snapshot must not append a frame.");

            now += TimeSpan.FromMilliseconds(10);
            calculator.RecordFrame(now);
            var measured = calculator.GetSnapshot();
            Check(measured.FrameTimeMs == 205 && measured.JitterMs == 195,
                "Expected only the 10 ms and 400 ms measured intervals.");
        });

        run("FrameRateMetricsCalculator flags a stall even when the high refresh average exceeds 55 fps", () =>
        {
            var now = TimeSpan.Zero;
            var calculator = new FrameRateMetricsCalculator(() => now);
            RecordSteadyFrames(calculator, ref now, frameCount: 166, intervalMs: 1000d / 165d);
            Check(Math.Abs(calculator.GetSnapshot().Fps - 165) < 0.1, "Steady 165 Hz capture was miscounted.");
            now += TimeSpan.FromMilliseconds(200);
            var stalled = calculator.GetSnapshot();
            Check(stalled.Fps is > 130 and < 135 && stalled.Smoothness == FrameRateSmoothness.Poor
                && stalled.FrameTimeSmoothness == FrameRateSmoothness.Poor && stalled.JitterMs > 15,
                $"The rolling average must not mask an ongoing high-refresh stall, got {stalled}.");
        });

        run("FrameRateMetricsCalculator maps 0..10 jitter levels and handles wraparound and anomalous timestamps", () =>
        {
            var now = TimeSpan.Zero;
            var calculator = new FrameRateMetricsCalculator(() => now);
            var systemTime = TimeSpan.FromSeconds(100);

            // 严重抖动：4ms 与 40ms 交替（标准差 18ms -> 应满格 10）
            calculator.RecordFrame(systemTime);
            for (int i = 0; i < 30; i++)
            {
                double stepMs = (i % 2 == 0) ? 4d : 40d;
                now += TimeSpan.FromMilliseconds(stepMs);
                systemTime += TimeSpan.FromMilliseconds(stepMs);
                calculator.RecordFrame(systemTime);
            }

            var severe = calculator.GetSnapshot();
            Check(severe.JitterMs >= 16d, $"Expected severe jitter >= 16ms, got {severe.JitterMs}.");
            Check(severe.JitterLevel == 10, $"Expected JitterLevel 10, got {severe.JitterLevel}.");
            Check(FrameRateMetricsCalculator.MapJitterToLevel(0.2d) == 0, "<0.5ms jitter should map to 0.");
            Check(FrameRateMetricsCalculator.MapJitterToLevel(0.8d) == 1, "0.8ms jitter should map to 1.");
            Check(FrameRateMetricsCalculator.MapJitterToLevel(16.0d) == 10, ">=16ms jitter should map to 10.");

            // 重复与回退时间戳不应产生 NaN/Infinity 或异常
            calculator.RecordFrame(systemTime);
            calculator.RecordFrame(systemTime - TimeSpan.FromSeconds(5));
            var afterBackwards = calculator.GetSnapshot();
            Check(afterBackwards == FrameRateSnapshot.Idle, "Backwards timestamp reset should leave a single frame (Idle).");

            // 超过环形缓冲区容量（1024）的连续高频写入不应出错
            var highFreqStart = TimeSpan.FromSeconds(200);
            for (int i = 0; i < 1500; i++)
            {
                now += TimeSpan.FromMilliseconds(2d);
                highFreqStart += TimeSpan.FromMilliseconds(2d);
                calculator.RecordFrame(highFreqStart);
            }

            var wrapped = calculator.GetSnapshot();
            Check(Math.Abs(wrapped.Fps - 500d) < 5d && wrapped.Smoothness == FrameRateSmoothness.Smooth,
                $"Expected ~500 fps after wraparound, got {wrapped.Fps}.");
        });

        run("FrameRateIndicator fades jitter blocks one at a time from left to right after a spike", () =>
        {
            var now = TimeSpan.Zero;
            var indicator = new FrameRateIndicator(new FrameRateMetricsCalculator(() => now));
            Border[] blocks =
            [
                indicator.JitterBlock0, indicator.JitterBlock1, indicator.JitterBlock2, indicator.JitterBlock3,
                indicator.JitterBlock4, indicator.JitterBlock5, indicator.JitterBlock6, indicator.JitterBlock7,
                indicator.JitterBlock8, indicator.JitterBlock9
            ];
            var smooth = new FrameRateSnapshot(60, 16.7, 0, FrameRateSmoothness.Smooth, FrameRateSmoothness.Smooth, 0);
            indicator.ApplySnapshot(new(24, 41.7, 18, FrameRateSmoothness.Poor, FrameRateSmoothness.Poor, 10));

            int[] fadeTimesMs = [3680, 4160, 4640, 5120, 5600, 6080, 6560, 7040, 7520, 8000];
            for (int tick = 1; tick <= 41; tick++)
            {
                now += TimeSpan.FromMilliseconds(200);
                indicator.ApplySnapshot(smooth);
                int expected = fadeTimesMs.Count(time => time > now.TotalMilliseconds);
                for (int i = 0; i < blocks.Length; i++)
                {
                    Check(blocks[i].Opacity == (i < expected ? 1 : 0),
                        $"Expected the rightmost {expected} blocks at {now}, mismatch at index {i}.");
                }
            }
        });

        run("FrameRateIndicator preserves lower levels, relights on spikes and clears decay on restart", () =>
        {
            var now = TimeSpan.Zero;
            var indicator = new FrameRateIndicator(new FrameRateMetricsCalculator(() => now));
            var spike = new FrameRateSnapshot(42, 23.8, 2.5, FrameRateSmoothness.Moderate, FrameRateSmoothness.Moderate, 3);
            var low = spike with { JitterMs = 0.8, JitterLevel = 1 };
            indicator.ApplySnapshot(spike);
            for (int i = 0; i < 15; i++)
            {
                now += TimeSpan.FromMilliseconds(200);
                indicator.ApplySnapshot(low);
            }
            Check(indicator.JitterBlock0.Opacity == 1 && indicator.JitterBlock1.Opacity == 0,
                "Sustained minor jitter should keep only the first block visible.");
            indicator.ApplySnapshot(spike);
            Check(indicator.JitterBlock2.Opacity == 1, "A second spike should immediately restore all three blocks.");
            now += TimeSpan.FromSeconds(4);
            indicator.ApplySnapshot(FrameRateSnapshot.Idle);
            Check(indicator.JitterBlock2.Opacity == 0 && indicator.JitterBlock1.Opacity == 1,
                "A late refresh during idle should remove only the leftmost block.");
            indicator.ApplySnapshot(spike);
            indicator.CaptureTarget = new Grid();
            Check(indicator.JitterBlock0.Opacity == 0 && indicator.JitterBlock2.Opacity == 0,
                "Changing capture targets should clear the old blocks.");
            indicator.ApplySnapshot(low);
            now += TimeSpan.FromMilliseconds(800);
            indicator.ApplySnapshot(FrameRateSnapshot.Idle);
            Check(indicator.JitterBlock0.Opacity == 0, "The old spike must not delay the new session's fade.");
        });

        run("FrameRateIndicator fades to frame time only after two seconds at the current display rate", () =>
        {
            WgcFrameRateSampler.ResetTestHooks();
            var now = TimeSpan.Zero;
            var calculator = new FrameRateMetricsCalculator(() => now);
            var indicator = new FrameRateIndicator(calculator)
            {
                CaptureTarget = new Grid(),
                HostWindow = 2,
                IsActive = true
            };
            indicator.Load();
            try
            {
                void Advance(int fps, int ticks)
                {
                    for (int i = 0; i < ticks; i++)
                    {
                        RecordSteadyFrames(calculator, ref now, fps / 5 + 1, 1000d / fps);
                        DispatcherTimer.LastCreated!.Advance();
                    }
                }

                Advance(60, 18);
                Check(indicator.FpsPillBorder.Opacity == 1, "60 fps must stay visible on a 165 Hz screen.");
                Advance(165, 12);
                Check(indicator.FpsPillBorder.Opacity == 1, "A brief full-rate burst should not hide FPS.");
                Advance(165, 5);
                Check(indicator.FpsPillBorder.Opacity == 0 && indicator.FrameTimePillBorder.Opacity == 1
                    && indicator.FrameTimeTextBlock.Text == "6.1ms", "Stable 165 Hz should hide the FPS pill.");
                Check(indicator.JitterBlock0.Opacity == 1, "Hiding FPS must not truncate the previous jitter spike.");
                Advance(165, 12);
                Check(indicator.JitterBlock0.Opacity == 0, "The previous jitter spike should finish fading.");

                indicator.ApplySnapshot(new(159, 6.29, 1.9, FrameRateSmoothness.Smooth, FrameRateSmoothness.Smooth, 3));
                Check(indicator.FpsPillBorder.Opacity == 0 && indicator.JitterBlock0.Opacity == 0,
                    "Minor fluctuations should not flash the FPS or bars.");
                indicator.ApplySnapshot(new(162, 6.17, 3.1, FrameRateSmoothness.Smooth, FrameRateSmoothness.Smooth, 4));
                Check(indicator.FpsPillBorder.Opacity == 1 && indicator.JitterBlock3.Opacity == 1,
                    "A jitter spike should bring the details back immediately.");
                Advance(165, 13);
                Check(indicator.FpsPillBorder.Opacity == 0, "Stable playback should hide FPS again.");
                now += TimeSpan.FromMilliseconds(200);
                DispatcherTimer.LastCreated!.Advance();
                Check(indicator.FpsPillBorder.Opacity == 1 && indicator.JitterBlock0.Opacity == 1,
                    "A stall should immediately restore the details.");

                indicator.HostWindow = 1;
                Advance(60, 18);
                Check(indicator.FpsPillBorder.Opacity == 0, "A 60 Hz screen should use its own full rate.");
                indicator.HostWindow = 0;
                Advance(60, 16);
                Check(indicator.FpsPillBorder.Opacity == 1, "Unknown display rate must not hide FPS.");
                indicator.HostWindow = 1;
                Advance(60, 18);
                indicator.IsActive = false;
                Check(indicator.Opacity == 0, "The entire overlay should fade out on disable.");
                indicator.IsActive = true;
                Check(indicator.Opacity == 1 && indicator.FpsPillBorder.Opacity == 1,
                    "Reactivation should start with both pills.");
            }
            finally
            {
                indicator.Unload();
                WgcFrameRateSampler.ResetTestHooks();
            }
        });

        run("FrameRateIndicator updates dual pills independently, grows 10 jitter blocks from right to left, and hides when WGC is unavailable", () =>
        {
            WgcFrameRateSampler.ResetTestHooks();
            try
            {
                var now = TimeSpan.Zero;
                var calculator = new FrameRateMetricsCalculator(() => now);
                var indicator = new FrameRateIndicator(calculator);
                var target = new Grid();

                Check(!indicator.IsActive && indicator.CaptureTarget is null, "Defaults should be inactive without target.");
                Check(indicator.Opacity == 0 && !indicator.IsHitTestVisible,
                    "Indicator should start transparent and non-hit-testable.");
                Check(indicator.HorizontalAlignment == HorizontalAlignment.Right
                    && indicator.VerticalAlignment == VerticalAlignment.Bottom,
                    "Indicator should default to bottom-right alignment.");

                indicator.CaptureTarget = target;
                indicator.IsActive = true;
                Check(indicator.Opacity == 0,
                    "Indicator should remain transparent until Loaded.");

                indicator.Load();
                var sampler = WgcFrameRateSampler.LastCreated;
                var timer = DispatcherTimer.LastCreated;
                Check(indicator.Opacity == 1 && sampler is { IsStarted: true },
                    "Indicator should start WGC sampler and become visible once Loaded and active.");
                Check(timer is { IsEnabled: true } && timer.Interval == TimeSpan.FromMilliseconds(200),
                    "Indicator should start a 200ms DispatcherTimer.");

                // 推入 60 fps 正常帧并触发刷新：双绿胶囊 + 深黑文字 + 0 抖动方块（全部透明）
                RecordSteadyFrames(calculator, ref now, frameCount: 30, intervalMs: 1000d / 60d);
                timer!.Advance();
                Check(indicator.FpsValueTextBlock.Text == "60" && indicator.FpsUnitTextBlock.Text == "fps",
                    $"Expected '60' + 'fps', got '{indicator.FpsValueTextBlock.Text}' + '{indicator.FpsUnitTextBlock.Text}'.");
                Check(indicator.FrameTimeTextBlock.Text == "16.7ms",
                    $"Expected '16.7ms', got '{indicator.FrameTimeTextBlock.Text}'.");
                Check(ReferenceEquals(indicator.FpsPillBorder.Background, indicator.Resources["SmoothBackgroundBrush"])
                    && ReferenceEquals(indicator.FrameTimePillBorder.Background, indicator.Resources["SmoothBackgroundBrush"]),
                    "Steady 60 fps should apply SmoothBackgroundBrush to both pills.");
                Check(ReferenceEquals(indicator.FpsValueTextBlock.Foreground, indicator.Resources["DarkPillTextBrush"])
                    && ReferenceEquals(indicator.FrameTimeTextBlock.Foreground, indicator.Resources["DarkPillTextBrush"]),
                    "Smooth bright green pills should use dark foreground text.");
                Check(indicator.JitterBlock0.Opacity == 0
                    && indicator.JitterBlock9.Opacity == 0,
                    "Zero jitter should fade out all 10 jitter blocks without gray placeholders.");

                // 验证上黄下绿独立着色 + 3 格抖动（仅右侧 JitterBlock0..2 可见，JitterBlock3..9 透明）
                indicator.ApplySnapshot(new FrameRateSnapshot(
                    160d, 5.9d, 2.5d, FrameRateSmoothness.Moderate, FrameRateSmoothness.Smooth, 3));
                Check(indicator.FpsValueTextBlock.Text == "160" && indicator.FrameTimeTextBlock.Text == "5.9ms",
                    "Dual-pill snapshot text did not update.");
                Check(ReferenceEquals(indicator.FpsPillBorder.Background, indicator.Resources["ModerateBackgroundBrush"])
                    && ReferenceEquals(indicator.FrameTimePillBorder.Background, indicator.Resources["SmoothBackgroundBrush"]),
                    "Top and bottom pills must color independently (yellow top, green bottom).");
                Check(indicator.JitterBlock0.Opacity == 1
                    && indicator.JitterBlock1.Opacity == 1
                    && indicator.JitterBlock2.Opacity == 1
                    && indicator.JitterBlock3.Opacity == 0
                    && indicator.JitterBlock9.Opacity == 0,
                    "JitterLevel 3 should show only rightmost 3 blocks (JitterBlock0..2).");

                // 验证 Poor 红底白字 + 满格 10 个抖动方块可见
                indicator.ApplySnapshot(new FrameRateSnapshot(
                    24d, 41.7d, 17.5d, FrameRateSmoothness.Poor, FrameRateSmoothness.Poor, 10));
                Check(ReferenceEquals(indicator.FpsPillBorder.Background, indicator.Resources["PoorBackgroundBrush"])
                    && ReferenceEquals(indicator.FrameTimePillBorder.Background, indicator.Resources["PoorBackgroundBrush"]),
                    "Poor state should apply PoorBackgroundBrush to both pills.");
                Check(ReferenceEquals(indicator.FpsValueTextBlock.Foreground, indicator.Resources["LightPillTextBrush"])
                    && ReferenceEquals(indicator.FrameTimeTextBlock.Foreground, indicator.Resources["LightPillTextBrush"]),
                    "Poor crimson pills should use light white foreground text.");
                Check(indicator.JitterBlock0.Opacity == 1
                    && indicator.JitterBlock9.Opacity == 1,
                    "JitterLevel 10 should show all 10 blocks.");

                // 运行期 WGC 失效时应静默隐藏并停止计时器
                sampler!.SimulateUnavailable();
                Check(indicator.Opacity == 0 && sampler.IsDisposed && !timer.IsEnabled,
                    "Async WGC unavailability should hide indicator, dispose sampler, and stop timer.");

                // 同步启动失败（如锁屏安全桌面限制）时保持隐藏且不抛异常
                WgcFrameRateSampler.TryStartOverride = (_, _) => false;
                indicator.IsActive = false;
                indicator.IsActive = true;
                Check(indicator.Opacity == 0,
                    "Synchronous WGC unavailability should keep indicator transparent.");

                // 卸载时清理
                WgcFrameRateSampler.TryStartOverride = null;
                indicator.IsActive = false;
                indicator.IsActive = true;
                var activeSampler = WgcFrameRateSampler.LastCreated!;
                var activeTimer = DispatcherTimer.LastCreated!;
                indicator.Unload();
                Check(indicator.Opacity == 0 && activeSampler.IsDisposed && !activeTimer.IsEnabled,
                    "Unload should stop timer, dispose sampler, and hide indicator.");
            }
            finally
            {
                WgcFrameRateSampler.ResetTestHooks();
            }
        });
    }

    private static void RecordSteadyFrames(
        FrameRateMetricsCalculator calculator,
        ref TimeSpan clock,
        int frameCount,
        double intervalMs)
    {
        var systemTime = TimeSpan.FromSeconds(10) + clock;
        for (int i = 0; i < frameCount; i++)
        {
            if (i > 0)
            {
                clock += TimeSpan.FromMilliseconds(intervalMs);
                systemTime += TimeSpan.FromMilliseconds(intervalMs);
            }

            calculator.RecordFrame(systemTime);
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
