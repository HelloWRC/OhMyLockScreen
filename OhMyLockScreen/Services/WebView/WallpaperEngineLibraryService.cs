using System.Text.Json;
using OhMyLockScreen.Core.Helpers.WallpaperEngine;
using OhMyLockScreen.Core.Models.WallpaperEngine;
using Windows.ApplicationModel;
using Windows.Storage;
using static OhMyLockScreen.Core.Models.WallpaperEngine.WallpaperEngineLibraryProtocol;

namespace OhMyLockScreen.Services.WebView;

public interface IWallpaperEngineLibraryService
{
    Task<WallpaperEngineLibraryResult> ScanAsync(string? additionalDirectory, CancellationToken token);
    Task<WallpaperEngineLibraryResult> StageAsync(WallpaperEngineLibraryItem item, CancellationToken token);
}

public sealed class WallpaperEngineLibraryResult : IDisposable
{
    internal WallpaperEngineLibraryResult(Guid id, IReadOnlyList<WallpaperEngineLibraryItem> items)
    {
        DirectoryPath = GetDirectory(id);
        Items = items;
    }

    public IReadOnlyList<WallpaperEngineLibraryItem> Items { get; }
    internal string DirectoryPath { get; }

    internal static string GetDirectory(Guid id) =>
        Path.Combine(ApplicationData.Current.LocalFolder.Path, RequestDirectoryName, id.ToString("N"));

    public void Dispose()
    {
        try
        {
            File.Delete(Path.Combine(DirectoryPath, ActiveFile));
            Directory.Delete(DirectoryPath, recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine(error);
        }
    }
}

public sealed class WallpaperEngineLibraryService : IWallpaperEngineLibraryService
{
    internal TimeSpan ScanTimeout { get; init; } = TimeSpan.FromMinutes(1);

    public Task<WallpaperEngineLibraryResult> ScanAsync(string? additionalDirectory, CancellationToken token) =>
        SendAsync(new WallpaperEngineLibraryRequest(Guid.NewGuid(), additionalDirectory, null), token);

    public Task<WallpaperEngineLibraryResult> StageAsync(WallpaperEngineLibraryItem item, CancellationToken token) =>
        SendAsync(new WallpaperEngineLibraryRequest(Guid.NewGuid(), null, item.ProjectDirectoryPath), token);

    private async Task<WallpaperEngineLibraryResult> SendAsync(
        WallpaperEngineLibraryRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var directory = WallpaperEngineLibraryResult.GetDirectory(request.RequestId);
        Directory.CreateDirectory(directory);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(request.SelectedProject == null ? ScanTimeout : TimeSpan.FromMinutes(15));
        try
        {
            var items = await RequestItemsAsync(directory, request, timeout.Token).ConfigureAwait(false);
            return new WallpaperEngineLibraryResult(request.RequestId, items);
        }
        catch (Exception error)
        {
            new WallpaperEngineLibraryResult(request.RequestId, []).Dispose();
            if (error is OperationCanceledException && !token.IsCancellationRequested)
            {
                throw new TimeoutException("读取 Wallpaper Engine 内容超时，请重试。", error);
            }

            throw;
        }
    }

    private static async Task<IReadOnlyList<WallpaperEngineLibraryItem>> RequestItemsAsync(
        string directory, WallpaperEngineLibraryRequest request, CancellationToken token)
    {
        var path = Path.Combine(directory, RequestFile);
        await File.WriteAllTextAsync(path + ".tmp", JsonSerializer.Serialize(request, JsonOptions), token).ConfigureAwait(false);
        File.Move(path + ".tmp", path);
        try
        {
            await LaunchAsync().WaitAsync(token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            File.Delete(path);
            if (request.SelectedProject is { } project)
            {
                return new[] { await WallpaperEngineLibraryScanner.StageAsync(project, directory, token) };
            }

            return await WallpaperEngineLibraryScanner.ScanAsync(
                WallpaperEngineLibraryScanner.DiscoverRoots(request.AdditionalDirectory), directory, token);
        }

        var responsePath = Path.Combine(directory, ResponseFile);
        while (!File.Exists(responsePath))
        {
            await Task.Delay(100, token).ConfigureAwait(false);
        }

        await using var stream = File.OpenRead(responsePath);
        var response = await JsonSerializer.DeserializeAsync<WallpaperEngineLibraryResponse>(stream, JsonOptions, token);
        if (response == null || response.RequestId != request.RequestId)
        {
            throw new InvalidDataException("壁纸库响应无效。");
        }

        if (response.Error != null)
        {
            throw new IOException(response.Error);
        }

        return response.Items;
    }

    private static async Task LaunchAsync() =>
        await FullTrustProcessLauncher.LaunchFullTrustProcessForCurrentAppAsync(ParameterGroupId);
}
