using OhMyLockScreen.Shared.Models.Mcp;
using OhMyLockScreen.Shared.Models.WallpaperEngine;

namespace OhMyLockScreen.NativeHost;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        switch (GetMode(args))
        {
            case "--audio-spectrum":
                await AudioSpectrumHost.RunAsync();
                return 0;
            case "--lock-screen-provider":
                return await LockScreenProviderHost.RunAsync();
            case "--lock-screen-unlock-pipe":
                return await LockScreenProviderHost.RunUnlockPipeAsync();
            case "--editor-window-recovery":
                return await EditorWindowRecovery.RunAsync();
            case WallpaperEngineLibraryProtocol.CommandLineArgument:
                return await WallpaperEngineLibraryHost.RunAsync();
            case McpHttpQueueProtocol.CommandLineArgument:
                return await McpHttpQueueHost.RunAsync();
            case "":
                return 0;
            default:
                return 2;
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
