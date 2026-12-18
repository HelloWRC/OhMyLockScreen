using System.Text.Json;
using OhMyLockScreen.Core.Helpers.WallpaperEngine;
using OhMyLockScreen.Core.Models.WallpaperEngine;
using Windows.Storage;
using static OhMyLockScreen.Core.Models.WallpaperEngine.WallpaperEngineLibraryProtocol;

namespace OhMyLockScreen.NativeHost;

internal static class WallpaperEngineLibraryHost
{
    internal static async Task<int> RunAsync(Func<string?, IEnumerable<string>>? discover = null)
    {
        var root = Path.Combine(ApplicationData.Current.LocalFolder.Path, RequestDirectoryName);
        if (!Directory.Exists(root))
        {
            return 2;
        }

        foreach (var directory in Directory.EnumerateDirectories(root))
        {
            if (!Guid.TryParseExact(Path.GetFileName(directory), "N", out var id))
            {
                continue;
            }

            var active = Path.Combine(directory, ActiveFile);
            try
            {
                // 多窗口可同时启动宿主，每个请求只由成功重命名的进程处理。
                File.Move(Path.Combine(directory, RequestFile), active);
            }
            catch (IOException)
            {
                continue;
            }

            using var cancellation = new CancellationTokenSource();
            await using var monitor = new Timer(_ =>
            {
                if (!File.Exists(active))
                {
                    cancellation.Cancel();
                }
            }, null, 250, 250);

            try
            {
                var response = await ProcessAsync(directory, id, discover ?? DiscoverRoots, cancellation.Token);
                var path = Path.Combine(directory, ResponseFile);
                await File.WriteAllTextAsync(path + ".tmp", JsonSerializer.Serialize(response, JsonOptions), cancellation.Token);
                File.Move(path + ".tmp", path);
                return response.Error == null ? 0 : 1;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or OperationCanceledException)
            {
                return 1;
            }
            finally
            {
                if (!File.Exists(active) && Directory.Exists(directory))
                {
                    try
                    {
                        Directory.Delete(directory, recursive: true);
                    }
                    catch (IOException)
                    {
                    }
                }
            }
        }

        return 2;
    }

    private static IEnumerable<string> DiscoverRoots(string? additionalDirectory)
    {
        var steamPath = OperatingSystem.IsWindows()
            ? Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string
            : null;
        return WallpaperEngineLibraryScanner.DiscoverRoots(additionalDirectory, steamPath);
    }

    private static async Task<WallpaperEngineLibraryResponse> ProcessAsync(
        string directory, Guid id, Func<string?, IEnumerable<string>> discover, CancellationToken token)
    {
        try
        {
            var json = await File.ReadAllTextAsync(Path.Combine(directory, ActiveFile), token);
            var request = JsonSerializer.Deserialize<WallpaperEngineLibraryRequest>(json, JsonOptions);
            if (request == null || request.RequestId != id)
            {
                throw new InvalidDataException("壁纸库请求无效。");
            }

            IReadOnlyList<WallpaperEngineLibraryItem> items = request.SelectedProject is { } project
                ? [await WallpaperEngineLibraryScanner.StageAsync(project, directory, token)]
                : await WallpaperEngineLibraryScanner.ScanAsync(discover(request.AdditionalDirectory), directory, token);
            return new WallpaperEngineLibraryResponse(id, items);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException
            or InvalidDataException or ArgumentException or NotSupportedException)
        {
            return new WallpaperEngineLibraryResponse(id, [], error.Message);
        }
    }
}
