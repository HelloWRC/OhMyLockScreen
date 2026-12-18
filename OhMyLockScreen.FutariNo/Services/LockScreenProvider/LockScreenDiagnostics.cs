using OhMyLockScreen.Core.Models.LockScreenProvider;
using Windows.ApplicationModel;
using Windows.Storage;

namespace OhMyLockScreen.FutariNo.Services.LockScreenProvider;

internal static class LockScreenDiagnostics
{
    internal static async Task TryWriteAsync(
        LockScreenProviderRequest request,
        LockScreenProviderResponse response,
        long? receivedTimestamp = null)
    {
        try
        {
            var directory = Path.Combine(
                ApplicationData.Current.LocalFolder.Path,
                LockScreenProviderProtocol.DiagnosticDirectoryName);
            Directory.CreateDirectory(directory);
            if (receivedTimestamp is long timestamp)
            {
                await LockScreenUnlockCommand.TryAppendReceiveLatencyAsync(directory, request, timestamp)
                    .ConfigureAwait(false);
            }

            var diagnostic = string.Join(
                Environment.NewLine,
                $"TimeUtc={DateTimeOffset.UtcNow:O}",
                $"PackageFamilyName={Package.Current.Id.FamilyName}",
                $"RequestId={request.RequestId}",
                $"Operation={request.Operation}",
                $"Success={response.Success}",
                $"IsEnabled={response.IsEnabled}",
                $"NeedsExplorerRestart={response.NeedsExplorerRestart}",
                $"Value={response.Value ?? "<null>"}",
                $"Error={response.Error ?? "<null>"}");
            await File.WriteAllTextAsync(
                Path.Combine(directory, LockScreenProviderProtocol.DiagnosticFileName),
                diagnostic).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // A failed diagnostic write must not change the result of a completed system operation.
        }
    }
}
