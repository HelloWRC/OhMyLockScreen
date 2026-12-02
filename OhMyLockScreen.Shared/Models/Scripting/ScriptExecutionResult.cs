using System.Text.Json.Nodes;

namespace OhMyLockScreen.Shared.Models.Scripting;

public sealed record ScriptLogEntry(string Level, string Message);

public sealed record ScriptExecutionResult(
    bool Success,
    JsonNode? Result,
    IReadOnlyList<ScriptLogEntry> Logs,
    string? Error = null,
    string? ErrorType = null,
    string? StackTrace = null,
    long ElapsedMilliseconds = 0);
