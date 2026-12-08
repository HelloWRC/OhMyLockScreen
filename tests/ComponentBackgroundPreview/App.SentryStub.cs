namespace OhMyLockScreen;

internal static class App
{
    internal static string? CurrentSentryUid { get; set; }

    internal static bool TryNormalizeSentryUid(string? raw, out string normalized)
    {
        if (Guid.TryParse(raw, out var parsed) && parsed != Guid.Empty)
        {
            normalized = parsed.ToString("D");
            return true;
        }

        normalized = string.Empty;
        return false;
    }
}
