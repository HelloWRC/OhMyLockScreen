using Microsoft.Extensions.Logging;
using OhMyLockScreen.Core.Models.Rpc;
using OhMyLockScreen.FutariNo.Services.EditorWindow;

namespace OhMyLockScreen.FutariNo;

internal static partial class Program
{
    private static async Task<int> Main(string[] args)
    {
        switch (GetMode(args))
        {
            case FutariNoStartup.Argument:
                return await RunHostAsync();
            case "--editor-window-recovery":
                using (var logging = LoggerFactory.Create(ConfigureLogging))
                {
                    return await EditorWindowRecovery.RunAsync(logging.CreateLogger(typeof(EditorWindowRecovery)));
                }
            default:
                return await ScreenSaver.RunAsync(args);
        }
    }

    private static string? GetMode(string[] args)
    {
        // FullTrustProcessLauncher can prepend the invoker's package-relative application ID.
        ReadOnlySpan<string> parameters = args;
        if (parameters is ["/InvokerPRAID:", "App", ..])
        {
            parameters = parameters[2..];
        }

        if (parameters.IsEmpty)
        {
            return string.Empty;
        }

        return parameters is [var mode] ? mode : null;
    }
}
