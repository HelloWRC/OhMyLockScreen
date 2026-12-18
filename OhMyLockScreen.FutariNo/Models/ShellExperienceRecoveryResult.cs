namespace OhMyLockScreen.FutariNo.Models;

internal sealed record ShellExperienceRecoveryResult(
    bool Succeeded,
    int HResult,
    bool WasRegistered,
    bool IsRegisteredAfter,
    IReadOnlyList<long> UnregisteredTokens,
    string Message);
