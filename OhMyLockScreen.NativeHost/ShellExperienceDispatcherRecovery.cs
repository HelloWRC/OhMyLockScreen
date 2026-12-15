namespace OhMyLockScreen.NativeHost;

internal interface IShellExperienceDispatcherSession : IDisposable
{
    int IsRegisteredApp(string appUserModelId, out bool isRegistered);

    int RegisterForShellExperienceViewEvents(string appUserModelId, string experienceId, out long token);

    int UnregisterForShellExperienceViewEvents(long token);

    int SetDefaultHandlerForAppUserModelId(long token);
}

internal sealed record ShellExperienceRecoveryResult(
    bool Succeeded,
    int HResult,
    bool WasRegistered,
    bool IsRegisteredAfter,
    IReadOnlyList<long> UnregisteredTokens,
    string Message);

internal static partial class ShellExperienceDispatcherRecovery
{
    internal const int ErrorInvalidState = unchecked((int)0x8007139F);
    internal const int TypeEElementNotFound = unchecked((int)0x8002802B);
    private const int EFail = unchecked((int)0x80004005);

    internal static ShellExperienceRecoveryResult Recover(
        IShellExperienceDispatcherSession session,
        string targetAppUserModelId,
        string probeExperienceId)
    {
        var unregisteredTokens = new List<long>();

        var hr = session.IsRegisteredApp(targetAppUserModelId, out var wasRegistered);
        if (hr != 0)
        {
            return new ShellExperienceRecoveryResult(false, hr, false, false, unregisteredTokens, "IsRegisteredApp(before) failed.");
        }

        if (!wasRegistered)
        {
            return new ShellExperienceRecoveryResult(
                false,
                0,
                false,
                false,
                unregisteredTokens,
                "Target AUMID is not registered in CShellExperienceDispatcher.");
        }

        hr = session.RegisterForShellExperienceViewEvents(targetAppUserModelId, probeExperienceId, out var probeToken);
        if (hr != 0 || probeToken <= 0)
        {
            return new ShellExperienceRecoveryResult(
                false,
                hr != 0 ? hr : EFail,
                true,
                true,
                unregisteredTokens,
                "RegisterForShellExperienceViewEvents(probe) failed.");
        }

        try
        {
            hr = session.SetDefaultHandlerForAppUserModelId(probeToken);
            if (hr != 0)
            {
                var message = hr == ErrorInvalidState
                    ? "Target AUMID already has an existing isDefault==1 handler; aborted safely without modifying tokens."
                    : "SetDefaultHandlerForAppUserModelId(probe) failed.";
                return new ShellExperienceRecoveryResult(false, hr, true, true, unregisteredTokens, message);
            }

            for (var token = probeToken - 1; token >= 1; token--)
            {
                var testHr = session.SetDefaultHandlerForAppUserModelId(token);
                if (testHr == TypeEElementNotFound || testHr != ErrorInvalidState)
                {
                    continue;
                }

                // Remove the probe and re-test token: only a token belonging to targetAppUserModelId
                // transitions from ERROR_INVALID_STATE (0x8007139F) to S_OK.
                var unregisterProbeHr = session.UnregisterForShellExperienceViewEvents(probeToken);
                if (unregisterProbeHr != 0)
                {
                    return new ShellExperienceRecoveryResult(
                        false,
                        unregisterProbeHr,
                        true,
                        true,
                        unregisteredTokens,
                        "Failed to unregister probe token during verification.");
                }

                probeToken = 0;

                var verifyHr = session.SetDefaultHandlerForAppUserModelId(token);
                if (verifyHr == 0)
                {
                    var unregisterTargetHr = session.UnregisterForShellExperienceViewEvents(token);
                    if (unregisterTargetHr != 0)
                    {
                        return new ShellExperienceRecoveryResult(
                            false,
                            unregisterTargetHr,
                            true,
                            true,
                            unregisteredTokens,
                            $"UnregisterForShellExperienceViewEvents(target) failed for token {token}.");
                    }

                    unregisteredTokens.Add(token);

                    if (session.IsRegisteredApp(targetAppUserModelId, out var stillRegistered) == 0 && !stillRegistered)
                    {
                        break;
                    }
                }

                hr = session.RegisterForShellExperienceViewEvents(targetAppUserModelId, probeExperienceId, out probeToken);
                if (hr != 0 || probeToken <= 0)
                {
                    probeToken = 0;
                    break;
                }

                hr = session.SetDefaultHandlerForAppUserModelId(probeToken);
                if (hr != 0)
                {
                    break;
                }
            }
        }
        finally
        {
            if (probeToken != 0)
            {
                _ = session.UnregisterForShellExperienceViewEvents(probeToken);
            }
        }

        hr = session.IsRegisteredApp(targetAppUserModelId, out var isRegisteredAfter);
        var succeeded = hr == 0 && !isRegisteredAfter && unregisteredTokens.Count > 0;
        var summary = succeeded
            ? "Recovered cleanly without restarting explorer.exe."
            : "Target AUMID is still registered after scan.";
        return new ShellExperienceRecoveryResult(succeeded, hr, true, isRegisteredAfter, unregisteredTokens, summary);
    }

    internal static async Task<int> ExecuteRecoveryWorkflowAsync(
        Func<bool> tryRecoverActivation,
        Action terminateRequestProcess,
        Func<Task> relaunchAsync,
        Func<Task<bool>> confirmRestartAsync,
        Func<bool> restartExplorer)
    {
        if (TryRunAutomaticRecovery(tryRecoverActivation))
        {
            try
            {
                terminateRequestProcess();
                await relaunchAsync();
                return 0;
            }
            catch (Exception exception)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"Automatic relaunch after ShellExperienceDispatcher recovery failed: {exception}");
            }
        }

        if (!await confirmRestartAsync())
        {
            return 0;
        }

        terminateRequestProcess();
        if (!restartExplorer())
        {
            throw new InvalidOperationException("无法重启 Windows 资源管理器。");
        }

        await relaunchAsync();
        return 0;
    }

    private static bool TryRunAutomaticRecovery(Func<bool> tryRecoverActivation)
    {
        try
        {
            return tryRecoverActivation();
        }
        catch (Exception exception)
        {
            System.Diagnostics.Debug.WriteLine($"Automatic ShellExperienceDispatcher recovery failed: {exception}");
            return false;
        }
    }
}
