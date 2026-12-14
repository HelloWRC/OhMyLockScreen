// Timing and format tokens adapted from ClassIsland's CountDownComponent, GPL-3.0.
using System.Globalization;
using System.Text.RegularExpressions;

namespace OhMyLockScreen.Models.Scene;

internal readonly partial record struct CountdownValue(TimeSpan Remaining, double ElapsedRatio, double RemainingRatio)
{
    public static CountdownValue Calculate(CountdownComponentSettings settings, DateTime now)
    {
        switch (settings.Source)
        {
            case CountdownSource.Today:
                return FromInterval(now.TimeOfDay.Ticks, TimeSpan.TicksPerDay);
            case CountdownSource.Week:
                var days = ((int)now.DayOfWeek - (int)settings.WeekStart + 7) % 7;
                return FromInterval(days * TimeSpan.TicksPerDay + now.TimeOfDay.Ticks, 7 * TimeSpan.TicksPerDay);
            case CountdownSource.Cycle:
                return FromCycle(settings, now);
            default:
                return FromInterval((now - settings.StartTime).Ticks, (settings.EndTime - settings.StartTime).Ticks);
        }
    }

    private static CountdownValue FromCycle(CountdownComponentSettings settings, DateTime now)
    {
        var before = settings.AdvancedCycleTiming ? settings.CycleBeforeDuration.Ticks : 0;
        var after = settings.AdvancedCycleTiming ? settings.CycleAfterDuration.Ticks : 0;
        var duration = settings.CycleDuration.Ticks;
        if (duration <= 0 || before < 0 || after < 0 || before > long.MaxValue - duration - after)
        {
            return default;
        }

        var period = before + duration + after;
        var elapsed = Math.Max(0, (now - settings.CycleStartTime).Ticks);
        if (settings.LimitCycles && elapsed / period >= settings.CycleCount)
        {
            return FromInterval(duration, duration);
        }

        return FromInterval(elapsed % period - before, duration);
    }

    private static CountdownValue FromInterval(long elapsed, long duration)
    {
        if (duration <= 0)
        {
            return default;
        }

        var remaining = duration - elapsed;
        var ratio = Math.Clamp((double)elapsed / duration, 0, 1);
        return new(TimeSpan.FromTicks(Math.Max(0, remaining)), ratio, 1 - ratio);
    }

    [GeneratedRegex("%[DHMSXdhmsxPpL]")]
    private static partial Regex Tokens();

    public string Format(string format) => Tokens().Replace(format, FormatToken);

    private string FormatToken(Match match)
    {
        var culture = CultureInfo.InvariantCulture;
        return match.ValueSpan[1] switch
        {
            'D' => Math.Ceiling(Remaining.TotalDays).ToString(culture),
            'H' => Math.Ceiling(Remaining.TotalHours).ToString(culture),
            'M' => Math.Ceiling(Remaining.TotalMinutes).ToString(culture),
            'S' => Math.Ceiling(Remaining.TotalSeconds).ToString(culture),
            'X' => Math.Ceiling(Remaining.TotalMilliseconds).ToString(culture),
            'd' => Remaining.Days.ToString(culture),
            'h' => Remaining.Hours.ToString(culture),
            'm' => Remaining.Minutes.ToString("00", culture),
            's' => Remaining.Seconds.ToString("00", culture),
            'x' => Remaining.Milliseconds.ToString("000", culture),
            'P' => Math.Round(ElapsedRatio, 2).ToString("P0", culture),
            'p' => ElapsedRatio.ToString("P2", culture),
            'L' => Math.Round(RemainingRatio, 2).ToString("P0", culture),
            _ => match.Value
        };
    }
}
