namespace OhMyLockScreen.Core.Models.LockScreenProvider;

public static class LockScreenProviderProtocol
{
    public const int ExcludedKeyMinBuild = 20348;
    public const string DefaultLockAppAumId = "Microsoft.LockApp_cw5n1h2txyewy!WindowsDefaultLockScreen";
    public const string DiagnosticDirectoryName = "LockScreenProvider";
    public const string DiagnosticFileName = "last-operation.txt";
    public const string ClientDiagnosticFileName = "last-client-operation.txt";
    public const string UnlockLatencyFileName = "unlock-latency.log";
}

public enum LockScreenProviderOperation
{
    Query = 0,
    Enable = 1,
    Disable = 2,
    Unlock = 3,
    RestartExplorer = 4
}

public sealed record LockScreenProviderRequest(string RequestId, LockScreenProviderOperation Operation)
{
    public long? UnlockStartTimestamp { get; init; }
}

public sealed record LockScreenProviderResponse(
    string RequestId,
    bool Success,
    bool IsEnabled,
    string? Value,
    string? Error)
{
    public string? EnableWarning { get; init; }

    public bool NeedsExplorerRestart { get; init; }
}
