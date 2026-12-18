using System.IO.Compression;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging.Abstractions;
using OhMyLockScreen.Core.Helpers.WallpaperEngine;
using OhMyLockScreen.Models.Features.Layout;
using OhMyLockScreen.Models.Scene;
using OhMyLockScreen.NativeHost;
using OhMyLockScreen.Services;
using OhMyLockScreen.Services.Scene;
using OhMyLockScreen.Services.WebView;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Models.Scene;
using OhMyLockScreen.Core.Models.WallpaperEngine;
using Windows.ApplicationModel;
using Windows.Storage;
using Windows.UI.Core;
using Windows.UI.Xaml;

internal static class WallpaperEngineImportTests
{
    private static string Root => ApplicationData.Current.LocalFolder.Path;

    internal static async Task RunAsync(Func<string, Func<Task>, Task> run)
    {
        await run("Wallpaper Engine discovers additional Steam libraries and rejects invalid entries", async () =>
        {
            var apps = Directory.CreateDirectory(Path.Combine(Root, "steamapps")).FullName;
            var library = Path.Combine(Root, "Steam Library");
            File.WriteAllText(Path.Combine(apps, "libraryfolders.vdf"),
                "\"path\"\t\"" + library.Replace(@"\", @"\\") + "\"");
            Check(WallpaperEngineLibraryScanner.GetSteamLibraries(Root).SequenceEqual([Root, library]),
                "Additional library path was lost.");
            var roots = WallpaperEngineLibraryScanner.DiscoverRoots(null, Root);
            Check(roots.Contains(Path.Combine(library, "steamapps", "workshop", "content", "431960")),
                "Steam root supplied by the native host was ignored.");

            Project("broken", "{");
            Project("scene", """{"type":"scene","file":"scene.pkg"}""", "scene.pkg");
            Project("escape", """{"type":"video","file":"../scene/scene.pkg"}""");
            Project("missing", """{"type":"web","file":"index.html"}""");
            Project("video", """{"type":"VIDEO","file":"clip.mp4","preview":"images/p.png"}""",
                "clip.mp4", "images/p.png");
            var service = SimulateHost();
            using (var scan = await service.ScanAsync(Path.Combine(Root, "projects"), default))
            {
                var video = scan.Items.Single();
                Check(video.Name == "video" && video.Author == "" && video.Kind == WallpaperEngineContentKind.Video,
                    "Missing metadata, deduplication or project type detection failed.");
                Check(File.Exists(video.PreviewPath) && !Directory.EnumerateFiles(scan.DirectoryPath, "*.mp4").Any()
                    && !File.Exists(Path.Combine(scan.DirectoryPath, WallpaperEngineLibraryProtocol.AssetFile)),
                    "Scanning should stage only a thumbnail.");
            }

            CheckCache();
        });

        await run("Wallpaper Engine stages independent video and bottom web layers without changing the active scene", async () =>
        {
            Project("video", """
                {"type":"video","file":"media/a.mp4","title":"Lake","description":"D","username":"U","license":"L"}
                """, "media/a.mp4");
            Project("web", """
                {"type":"web","file":"pages/start.html","title":"Clock","author":"Author","general":{"properties":{}}}
                """, "pages/start.html", "images/asset.png", "app.js");
            var library = SimulateHost();
            using var settings = new SettingsService(NullLogger<SettingsService>.Instance, Path.Combine(Root, "settings.json"));
            using var scenes = new SceneService(settings, NullLogger<SceneService>.Instance, Root);
            await settings.LoadSettingsAsync();
            scenes.Initialize();
            var active = scenes.ActiveSceneId;
            var storage = new SceneBlobStorageService(scenes);
            var importer = new WallpaperEngineImportService(scenes, library);
            WallpaperEngineLibraryItem[] items;
            using (var scan = await library.ScanAsync(null, default))
            {
                items = scan.Items.ToArray();
            }

            var dispatcher = new CoreDispatcher();
            foreach (var item in items)
            {
                await importer.ImportAsync(item, item.Kind == WallpaperEngineContentKind.Web, dispatcher, default);
            }

            CheckCache();
            Check(scenes.ActiveSceneId == active, "Import changed the active scene.");
            scenes.Reload();
            var all = scenes.GetScenes();
            Check(all.Count == 3 && scenes.ActiveSceneId == active, "Import changed the active scene or count.");
            var video = scenes.Load(all.Single(item => item.Name == "Lake").Id);
            Check(video is { Description: "D", Author: "U", License: "L", Layers.Count: 0 }
                && video.Background is { Mode: BackgroundMode.Video, EnableSound: false }, "Incorrect video scene.");
            Check(video.Background.BlobId == Convert.ToHexStringLower(SHA256.HashData("media/a.mp4"u8))
                && File.Exists(storage.GetBlobFilePath(video.SceneId, video.Background.BlobId)), "Incorrect video blob.");

            var web = scenes.Load(all.Single(item => item.Name == "Clock").Id);
            var pending = scenes.GetPendingPreviews().Select(item => item.SceneId).ToHashSet();
            Check(pending.Contains(video.SceneId) && pending.Contains(web.SceneId),
                "Wallpaper Engine imports did not schedule independent local previews.");
            Check(web.Author == "Author" && web.Layers.Count > 1 && web.Layers[0] is { Kind: LayoutKind.Grid, IsVisible: true },
                "Missing bottom layer or default scene components.");
            var component = web.Layers[0].Children.Single();
            var config = (WebView2ComponentSettings)component.Settings!;
            Check(component.Id == "omls.components.webView2" && config is
            {
                SourceMode: WebView2SourceMode.LocalPackage, PackageFileName: "Clock.zip",
                EntryFile: "pages/start.html", AllowInteraction: false,
                WallpaperEngineLifecycleMode: WallpaperEngineLifecycleMode.Screensaver
            }, "Incorrect web component configuration.");
            Check(component.Features.Single().Settings is LayoutFeatureSettings
            {
                HorizontalAlignment: HorizontalAlignment.Stretch, VerticalAlignment: VerticalAlignment.Stretch,
                IsAutoWidth: true, IsAutoHeight: true
            }, "Web component is not stretched.");
            var zip = storage.GetBlobFilePath(web.SceneId, config.PackageBlobId)!;
            Check(config.PackageBlobId == Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(zip))),
                "Incorrect ZIP hash.");
            using var archive = ZipFile.OpenRead(zip);
            Check(archive.Entries.Select(entry => entry.FullName).ToHashSet().SetEquals(
                ["project.json", "pages/start.html", "images/asset.png", "app.js"]), "Web project was incomplete.");
        });

        await run("Wallpaper Engine times out an unresponsive host and releases the request", async () =>
        {
            var library = new WallpaperEngineLibraryService { ScanTimeout = TimeSpan.FromMilliseconds(100) };
            try
            {
                using var ignored = await library.ScanAsync(null, default);
                throw new Exception("The host did not respond but the scan succeeded.");
            }
            catch (TimeoutException)
            {
                CheckCache();
            }
        });

        await run("Wallpaper Engine excludes linked entries and refuses links inside web archives", async () =>
        {
            var video = Project("video", """{"type":"video","file":"link/clip.mp4"}""");
            var web = Project("web", """{"type":"web","file":"index.html"}""", "index.html");
            var outside = Directory.CreateDirectory(Path.Combine(Root, "outside")).FullName;
            File.WriteAllText(Path.Combine(outside, "clip.mp4"), "outside");
            try
            {
                Directory.CreateSymbolicLink(Path.Combine(video, "link"), outside);
                Directory.CreateSymbolicLink(Path.Combine(web, "link"), outside);
            }
            catch (Exception error) when (error is UnauthorizedAccessException || (error.HResult & 0xffff) == 1314)
            {
                Console.WriteLine("Symbolic link creation is unavailable on this host.");
                return;
            }

            var library = SimulateHost();
            using var scan = await library.ScanAsync(null, default);
            Check(scan.Items.Single().Name == "web", "A linked video entry was accepted.");
            try
            {
                using var ignored = await library.StageAsync(scan.Items.Single(), default);
                throw new Exception("A linked directory was included in the ZIP.");
            }
            catch (IOException error) when (error.Message.Contains("链接"))
            {
            }
        });

        await run("Failed or canceled Wallpaper Engine imports clean up and allow the next project", async () =>
        {
            var broken = Project("broken", """{"type":"video","file":"clip.mp4"}""", "clip.mp4");
            Project("working", """{"type":"video","file":"clip.mp4"}""", "clip.mp4");
            var library = SimulateHost();
            using var settings = new SettingsService(NullLogger<SettingsService>.Instance, Path.Combine(Root, "settings.json"));
            using var scenes = new SceneService(settings, NullLogger<SceneService>.Instance, Root);
            scenes.Initialize();
            var importer = new WallpaperEngineImportService(scenes, library);
            using (var scan = await library.ScanAsync(null, default))
            {
                File.Delete(Path.Combine(broken, "clip.mp4"));
                try
                {
                    await importer.ImportAsync(scan.Items[0], true, new CoreDispatcher(), default);
                    throw new Exception("Removed video was accepted.");
                }
                catch (IOException)
                {
                    Check(scenes.GetScenes().Count == 1, "Failed import left a phantom scene.");
                }

                await importer.ImportAsync(scan.Items[1], true, new CoreDispatcher(), default);
                Check(scenes.GetScenes().Count == 2, "Following import failed.");
            }

            using var cancellation = new CancellationTokenSource();
            FullTrustProcessLauncher.Launch = _ =>
            {
                cancellation.Cancel();
                return Task.CompletedTask;
            };
            try
            {
                using var ignored = await library.ScanAsync(null, cancellation.Token);
                throw new Exception("Scan was not canceled.");
            }
            catch (OperationCanceledException)
            {
                CheckCache();
            }
        });
    }

    private static WallpaperEngineLibraryService SimulateHost()
    {
        FullTrustProcessLauncher.Launch = async group =>
        {
            Check(group == WallpaperEngineLibraryProtocol.ParameterGroupId, "Incorrect parameter group.");
            var root = Path.Combine(Root, "projects");
            await WallpaperEngineLibraryHost.RunAsync(extra => new[] { root, extra ?? root });
        };
        return new WallpaperEngineLibraryService();
    }

    private static string Project(string name, string json, params string[] files)
    {
        var directory = Directory.CreateDirectory(Path.Combine(Root, "projects", name)).FullName;
        File.WriteAllText(Path.Combine(directory, "project.json"), json);
        foreach (var file in files)
        {
            var path = Path.Combine(directory, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, file);
        }

        return directory;
    }

    private static void CheckCache() =>
        Check(!Directory.EnumerateFileSystemEntries(Path.Combine(Root, WallpaperEngineLibraryProtocol.RequestDirectoryName)).Any(),
            "Temporary files were not released.");

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new Exception(message);
        }
    }
}
