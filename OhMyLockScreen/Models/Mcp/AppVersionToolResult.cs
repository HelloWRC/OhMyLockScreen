namespace OhMyLockScreen.Models.Mcp;

public sealed record AppVersionToolResult(
    string Version,
    string LongVersion,
    string CodeName,
    string GitHash,
    string GitBranch);
