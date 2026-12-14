namespace OhMyLockScreen.Controls.Components;

internal sealed class DisplayTimeZoneResolver
{
    private string? _cachedTimeZoneId;
    private TimeZoneInfo? _cachedTimeZone;

    public DateTimeOffset GetNow(TimeProvider timeProvider, bool useCustomTimeZone, string? timeZoneId)
    {
        if (!useCustomTimeZone || string.IsNullOrWhiteSpace(timeZoneId))
        {
            return timeProvider.GetLocalNow();
        }

        if (!string.Equals(_cachedTimeZoneId, timeZoneId, StringComparison.Ordinal))
        {
            _cachedTimeZoneId = timeZoneId;
            _cachedTimeZone = TimeZoneInfo.TryFindSystemTimeZoneById(timeZoneId, out var resolved)
                ? resolved
                : null;
        }

        return _cachedTimeZone != null
            ? TimeZoneInfo.ConvertTime(timeProvider.GetUtcNow(), _cachedTimeZone)
            : timeProvider.GetLocalNow();
    }
}
