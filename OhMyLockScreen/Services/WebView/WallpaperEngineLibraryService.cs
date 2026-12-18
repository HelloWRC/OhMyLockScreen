using OhMyLockScreen.Core.Abstractions.Services.WallpaperEngine;
using OhMyLockScreen.Core.Helpers.WallpaperEngine;
using OhMyLockScreen.Core.Models.WallpaperEngine;
using OhMyLockScreen.Core.Services.Rpc;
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
    private readonly string _localFolder;
    private readonly Guid _requestId;

    internal WallpaperEngineLibraryResult(string localFolder, Guid id, IReadOnlyList<WallpaperEngineLibraryItem> items)
    {
        _localFolder = localFolder;
        _requestId = id;
        DirectoryPath = GetDirectory(_localFolder, id);
        Items = items;
    }

    public IReadOnlyList<WallpaperEngineLibraryItem> Items { get; }
    internal string DirectoryPath { get; }

    public void Dispose() => ReleaseAssets(_localFolder, _requestId);
}

public sealed class WallpaperEngineLibraryService(IWallpaperEngineLibraryRpc library) : IWallpaperEngineLibraryService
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
        var localFolder = ApplicationData.Current.LocalFolder.Path;
        var directory = GetDirectory(localFolder, request.RequestId);
        Directory.CreateDirectory(directory);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(request.SelectedProject == null ? ScanTimeout : TimeSpan.FromMinutes(15));
        try
        {
            if (!IsStagingDirectory(directory))
            {
                throw new InvalidDataException("壁纸库暂存目录无效。");
            }

            var items = await RequestItemsAsync(directory, request, timeout.Token).ConfigureAwait(false);
            timeout.Token.ThrowIfCancellationRequested();
            return new WallpaperEngineLibraryResult(localFolder, request.RequestId, items);
        }
        catch (Exception error)
        {
            ReleaseAssets(localFolder, request.RequestId);
            if (error is OperationCanceledException && !token.IsCancellationRequested)
            {
                throw new TimeoutException("读取 Wallpaper Engine 内容超时，请重试。", error);
            }

            throw;
        }
    }

    private async Task<IReadOnlyList<WallpaperEngineLibraryItem>> RequestItemsAsync(
        string directory, WallpaperEngineLibraryRequest request, CancellationToken token)
    {
        WallpaperEngineLibraryResponse response;
        try
        {
            response = await library.ReadWallpaperEngineLibraryAsync(request, token)
                .WaitAsync(token).ConfigureAwait(false);
        }
        catch (RpcUnavailableException)
        {
            // 只在请求尚未发出时回退，避免与正在暂存同一份资产的宿主竞争。
            token.ThrowIfCancellationRequested();
            if (request.SelectedProject is { } project)
            {
                return [await WallpaperEngineLibraryScanner.StageAsync(project, directory, token).ConfigureAwait(false)];
            }

            return await WallpaperEngineLibraryScanner.ScanAsync(
                WallpaperEngineLibraryScanner.DiscoverRoots(request.AdditionalDirectory), directory, token).ConfigureAwait(false);
        }

        if (response is null || response.RequestId != request.RequestId)
        {
            throw new InvalidDataException("壁纸库响应无效。");
        }

        if (response.Error != null)
        {
            throw new IOException(response.Error);
        }

        return response.Items;
    }
}
