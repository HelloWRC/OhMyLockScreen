using System.ComponentModel;
using ModelContextProtocol.Server;
using OhMyLockScreen.Models.Mcp;
using OhMyLockScreen.Shared;

namespace OhMyLockScreen.Services.Mcp.Tools;

[McpServerToolType]
public sealed class AppInfoMcpTools
{
    [McpServerTool(
        Name = "get_app_version",
        Title = "获取应用版本",
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        OpenWorld = false)]
    [Description("获取 OhMyLockScreen 当前应用的版本号、代号与 Git 构建信息。")]
    public AppVersionToolResult GetAppVersion()
    {
        return new AppVersionToolResult(
            IAppHost.AppVersion,
            IAppHost.AppVersionLong,
            IAppHost.AppCodeName,
            IAppHost.AppGitHash,
            IAppHost.AppGitBranch);
    }
}
