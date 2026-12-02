namespace OhMyLockScreen.Shared.Models.Scripting;

public sealed record ScriptExecutionOptions
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);
    public const int DefaultMaxStatements = 200_000;
    public const int DefaultMaxRecursionDepth = 128;
    public const long DefaultMemoryLimitBytes = 64L * 1024 * 1024;

    public TimeSpan Timeout { get; init; } = DefaultTimeout;

    public int MaxStatements { get; init; } = DefaultMaxStatements;

    public int MaxRecursionDepth { get; init; } = DefaultMaxRecursionDepth;

    public long MemoryLimitBytes { get; init; } = DefaultMemoryLimitBytes;
}
