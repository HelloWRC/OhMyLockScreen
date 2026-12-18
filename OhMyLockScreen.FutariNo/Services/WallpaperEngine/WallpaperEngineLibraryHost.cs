using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OhMyLockScreen.Core.Abstractions.Services.WallpaperEngine;
using OhMyLockScreen.Core.Helpers.WallpaperEngine;
using OhMyLockScreen.Core.Models.WallpaperEngine;
using Windows.Storage;
using static OhMyLockScreen.Core.Models.WallpaperEngine.WallpaperEngineLibraryProtocol;

namespace OhMyLockScreen.FutariNo.Services.WallpaperEngine;

internal sealed class WallpaperEngineLibraryHost : IWallpaperEngineLibraryRpc
{
    private readonly Func<string?, IEnumerable<string>> _discover;
    private readonly CancellationToken _stopping;
    private readonly ILogger<WallpaperEngineLibraryHost>? _logger;

    public WallpaperEngineLibraryHost(IHostApplicationLifetime lifetime, ILogger<WallpaperEngineLibraryHost> logger)
        : this(DiscoverRoots, lifetime.ApplicationStopping)
    {
        _logger = logger;
    }

    internal WallpaperEngineLibraryHost(Func<string?, IEnumerable<string>> discover, CancellationToken stopping = default)
    {
        _discover = discover;
        _stopping = stopping;
    }

    public async Task<WallpaperEngineLibraryResponse> ReadWallpaperEngineLibraryAsync(
        WallpaperEngineLibraryRequest request, CancellationToken cancellationToken)
    {
        var localFolder = ApplicationData.Current.LocalFolder.Path;
        var directory = GetDirectory(localFolder, request.RequestId);
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stopping);
        var token = operation.Token;
        try
        {
            token.ThrowIfCancellationRequested();
            if (request.RequestId == Guid.Empty || !IsStagingDirectory(directory))
            {
                return new(request.RequestId, [], "壁纸库暂存目录无效。");
            }

            IReadOnlyList<WallpaperEngineLibraryItem> items = request.SelectedProject is { } project
                ? [await WallpaperEngineLibraryScanner.StageAsync(project, directory, token).ConfigureAwait(false)]
                : await WallpaperEngineLibraryScanner.ScanAsync(_discover(request.AdditionalDirectory), directory, token)
                    .ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            _logger?.LogInformation("Wallpaper Engine {Operation}完成，共 {Count} 项",
                request.SelectedProject is null ? "扫描" : "暂存", items.Count);
            return new(request.RequestId, items);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException
            or InvalidDataException or ArgumentException or NotSupportedException)
        {
            token.ThrowIfCancellationRequested();
            _logger?.LogWarning("Wallpaper Engine {Operation}失败，错误类型 {ErrorType}",
                request.SelectedProject is null ? "扫描" : "暂存", error.GetType().Name);
            return new(request.RequestId, [], error.Message);
        }
        finally
        {
            if (token.IsCancellationRequested)
            {
                ReleaseAssets(localFolder, request.RequestId);
            }
        }
    }

    private static IEnumerable<string> DiscoverRoots(string? additionalDirectory)
    {
        var steamPath = OperatingSystem.IsWindows()
            ? Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string
            : null;
        return WallpaperEngineLibraryScanner.DiscoverRoots(additionalDirectory, steamPath);
    }
}
