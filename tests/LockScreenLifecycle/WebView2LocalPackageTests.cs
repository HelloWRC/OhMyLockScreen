using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using OhMyLockScreen.Controls.Components;
using OhMyLockScreen.Helpers.UI;
using OhMyLockScreen.Models.Scene;
using OhMyLockScreen.Services;
using OhMyLockScreen.Services.Scene;
using OhMyLockScreen.Services.WebView;
using OhMyLockScreen.Shared.Helpers;
using OhMyLockScreen.Shared.Helpers.Serialization;
using OhMyLockScreen.Shared.Models.Scene;
using Windows.Storage;

internal static class WebView2LocalPackageTests
{
    internal static async Task RunAsync(Action<string, Action> run, Func<string, Func<Task>, Task> runAsync)
    {
        AutoJsonPolymorphicRegistrationHelper.DiscoverAndRegisterForAssembly(typeof(SceneSettings).Assembly);
        AutoJsonPolymorphicRegistrationHelper.DiscoverAndRegisterForAssembly(typeof(WebView2ComponentSettings).Assembly);

        run("WebView2ComponentSettings keeps legacy website defaults and validates virtual host paths", () =>
        {
            using var legacyStream = new MemoryStream(Encoding.UTF8.GetBytes(
                """{"$type":"omls.webView2","Uri":"https://example.com","AllowInteraction":true}"""));
            var legacy = ConfigureFileHelper.LoadConfigUnWrapped<WebView2ComponentSettings>(legacyStream);
            Check(legacy.SourceMode == WebView2SourceMode.Website, "Legacy settings should default to Website mode.");
            Check(legacy.Uri == "https://example.com" && legacy.AllowInteraction, "Legacy URI and AllowInteraction should persist.");
            Check(legacy.EntryFile == "index.html", "Default entry file should be index.html.");

            var local = new WebView2ComponentSettings
            {
                SourceMode = WebView2SourceMode.LocalPackage,
                PackageBlobId = new string('a', 64),
                PackageFileName = "demo.zip",
                EntryFile = "sub/main.html",
                AllowInteraction = true
            };
            using var roundTripStream = new MemoryStream();
            ConfigureFileHelper.SaveConfig(roundTripStream, local);
            roundTripStream.Position = 0;
            var reloaded = ConfigureFileHelper.LoadConfigUnWrapped<WebView2ComponentSettings>(roundTripStream);
            Check(reloaded.SourceMode == WebView2SourceMode.LocalPackage
                && reloaded.PackageBlobId == local.PackageBlobId
                && reloaded.PackageFileName == "demo.zip"
                && reloaded.EntryFile == "sub/main.html",
                "LocalPackage settings should survive JSON round-trip.");

            var nodeId = Guid.Parse("11223344-5566-7788-99aa-bbccddeeff00");
            var uri = WebView2ComponentSettings.BuildLocalPackageEntryUri(nodeId, "dir/中文 页面.html");
            Check(uri != null && uri.Host == "112233445566778899aabbccddeeff00.webview-component",
                "Virtual host should use component NodeId.");
            Check(WebView2ComponentSettings.TryExtractVirtualEntryPath(uri, nodeId) == "dir/中文 页面.html",
                "Virtual path extraction should decode UTF-8 and spaces.");
            Check(WebView2ComponentSettings.TryExtractVirtualEntryPath(new Uri($"https://{nodeId:N}.webview-component/"), nodeId) == string.Empty,
                "Root virtual path should resolve to empty string.");
            Check(WebView2ComponentSettings.TryExtractVirtualEntryPath(new Uri($"https://{nodeId:N}.webview-component/%2e%2e/secret.txt"), nodeId) == null,
                "Encoded traversal path must be rejected.");
            Check(WebView2ComponentSettings.TryExtractVirtualEntryPath(new Uri($"https://{nodeId:N}.webview-component/a%2fb.html"), nodeId) == null,
                "Encoded slash inside segment must be rejected.");
            Check(WebView2ComponentSettings.TryExtractVirtualEntryPath(new Uri($"http://{nodeId:N}.webview-component/index.html"), nodeId) == null,
                "Non-HTTPS virtual URI must be rejected.");
            Check(WebView2ComponentSettings.TryExtractVirtualEntryPath(new Uri($"https://{Guid.NewGuid():N}.webview-component/index.html"), nodeId) == null,
                "Mismatched component virtual host must be rejected.");
        });

        run("WebPackageArchiveInspector resolves default index.html, Wallpaper Engine project.json, and file tree", () =>
        {
            var standardZip = CreateZipBytes(
                ("__MACOSX/._index.html", "junk"),
                ("../escape.html", "evil"),
                ("assets/app.js", "console.log('ok');"),
                ("assets/logo.png", "png"),
                ("index.html", "<html></html>"),
                ("pages/about.html", "<html>about</html>"));
            using (var ms = new MemoryStream(standardZip))
            {
                var result = WebPackageArchiveInspector.Inspect(ms);
                Check(!result.IsWallpaperEngineWebWallpaper, "Standard ZIP should not be marked as Wallpaper Engine.");
                Check(result.DefaultEntryFile == "index.html", "Root index.html should be chosen by default.");
                Check(result.Files.Count == 4, "Ignored and traversal entries must be excluded.");
                Check(result.RootNodes.Count == 3
                    && result.RootNodes[0].IsDirectory && result.RootNodes[0].Name == "assets"
                    && result.RootNodes[1].IsDirectory && result.RootNodes[1].Name == "pages"
                    && !result.RootNodes[2].IsDirectory && result.RootNodes[2].Name == "index.html" && result.RootNodes[2].IsHtmlFile,
                    "Tree should place sorted directories before files and flag HTML files.");
            }

            var wrappedZip = CreateZipBytes(
                ("my-site/index.html", "<html>wrapped</html>"),
                ("my-site/style.css", "body{}"));
            using (var ms = new MemoryStream(wrappedZip))
            {
                var result = WebPackageArchiveInspector.Inspect(ms);
                Check(result.DefaultEntryFile == "my-site/index.html", "Single wrapped folder index.html should be detected.");
            }

            const string projectJson = """
                {
                  "title": "Aurora Clock",
                  "type": "web",
                  "file": "./pages/wallpaper.html",
                  "general": {
                    "properties": {
                      "schemecolor": { "type": "color", "value": "0.1 0.2 0.3" },
                      "speed": { "type": "slider", "value": 2.5 },
                      "header_only": { "type": "text", "text": "Section" }
                    }
                  }
                }
                """;
            var wallpaperZip = CreateZipBytes(
                ("aurora/project.json", projectJson),
                ("aurora/index.html", "<html>fallback</html>"),
                ("aurora/pages/wallpaper.html", "<html>we</html>"));
            using (var ms = new MemoryStream(wallpaperZip))
            {
                var result = WebPackageArchiveInspector.Inspect(ms);
                Check(result.IsWallpaperEngineWebWallpaper, "Wallpaper Engine web wallpaper should be detected.");
                Check(result.WallpaperEngineProject!.Title == "Aurora Clock", "Wallpaper title should be parsed.");
                Check(result.DefaultEntryFile == "aurora/pages/wallpaper.html",
                    "Wallpaper Engine file entry should override index.html.");

                using var propsDoc = JsonDocument.Parse(result.WallpaperEngineProject.DefaultPropertiesJson);
                Check(propsDoc.RootElement.GetProperty("schemecolor").GetProperty("value").GetString() == "0.1 0.2 0.3",
                    "Color property default value should be extracted.");
                Check(propsDoc.RootElement.GetProperty("speed").GetProperty("value").GetDouble() == 2.5,
                    "Numeric property default value should be extracted.");
                Check(!propsDoc.RootElement.TryGetProperty("header_only", out _),
                    "Properties without a value field should be skipped.");

                var shim = WallpaperEngineShimScriptBuilder.BuildInitScript(result.WallpaperEngineProject);
                Check(shim.Contains("wallpaperPropertyListener", StringComparison.Ordinal)
                    && shim.Contains("wallpaperRegisterAudioListener", StringComparison.Ordinal)
                    && shim.Contains("applyUserProperties", StringComparison.Ordinal)
                    && shim.Contains("0.1 0.2 0.3", StringComparison.Ordinal),
                    "Wallpaper Engine shim script should include listener dispatch, audio shim, and defaults.");
            }

            var nonWebWallpaperZip = CreateZipBytes(
                ("project.json", """{"type":"video","file":"movie.mp4"}"""),
                ("movie.mp4", "video"),
                ("index.html", "<html>normal</html>"));
            using (var ms = new MemoryStream(nonWebWallpaperZip))
            {
                var result = WebPackageArchiveInspector.Inspect(ms);
                Check(!result.IsWallpaperEngineWebWallpaper && result.DefaultEntryFile == "index.html",
                    "Non-web Wallpaper Engine project.json should not override web entry detection.");
            }

            var invalidPassed = false;
            try
            {
                using var corrupt = new MemoryStream(Encoding.UTF8.GetBytes("not a zip archive"));
                _ = WebPackageArchiveInspector.Inspect(corrupt);
            }
            catch (InvalidDataException)
            {
                invalidPassed = true;
            }
            Check(invalidPassed, "Corrupted ZIP should throw InvalidDataException.");
        });

        await runAsync("WebPackageCacheService extracts ZIP entries by SHA-512 into temp cache with deduplication and Range parsing", async () =>
        {
            var tempRoot = Path.Combine(ApplicationData.Current.TemporaryFolder.Path, "wvc");
            var cache = new WebPackageCacheService(tempRoot);

            var payloadA = Encoding.UTF8.GetBytes("<html><body>Hello 本地网页</body></html>");
            var expectedSha512A = Convert.ToHexStringLower(SHA512.HashData(payloadA));
            var zipPath1 = Path.Combine(ApplicationData.Current.LocalFolder.Path, "pkg1.zip");
            var zipPath2 = Path.Combine(ApplicationData.Current.LocalFolder.Path, "pkg2.zip");
            File.WriteAllBytes(zipPath1, CreateZipBytes(
                ("Index.html", Encoding.UTF8.GetString(payloadA)),
                ("assets/脚本.mjs", "export const v = 1;")));
            File.WriteAllBytes(zipPath2, CreateZipBytes(
                ("same.html", Encoding.UTF8.GetString(payloadA))));

            var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
                cache.EnsureExtractedAsync(zipPath1, "blob-1", "index.html")));
            Check(results.All(r => r != null), "Case-insensitive entry extraction should succeed.");
            var extracted = results[0]!;
            Check(Path.GetFileName(extracted.FilePath) == expectedSha512A,
                "Extracted cache file name must equal the content SHA-512 hash.");
            Check(File.ReadAllBytes(extracted.FilePath).SequenceEqual(payloadA),
                "Extracted cache file content must match ZIP entry bytes.");
            Check(extracted.ContentType == "text/html; charset=utf-8", "HTML MIME type should be resolved.");
            Check(Directory.GetFiles(tempRoot, $"{WebPackageCacheService.TemporaryExtractionPrefix}*").Length == 0,
                "Extraction must not leave temporary staging files.");

            var extractedFromSecondZip = await cache.EnsureExtractedAsync(zipPath2, "blob-2", "same.html");
            Check(extractedFromSecondZip != null && extractedFromSecondZip.FilePath == extracted.FilePath,
                "Identical content across different ZIPs should share the same SHA-512 cache file.");

            var scriptResource = await cache.EnsureExtractedAsync(zipPath1, "blob-1", "assets/脚本.mjs");
            Check(scriptResource != null && scriptResource.ContentType == "text/javascript; charset=utf-8",
                "UTF-8 entry names and .mjs MIME type should resolve.");

            var missing = await cache.EnsureExtractedAsync(zipPath1, "blob-1", "does-not-exist.css");
            Check(missing == null, "Missing ZIP entry should return null.");

            Check(WebPackageCacheService.GetContentType("a.wasm") == "application/wasm", "WASM MIME type mismatch.");
            Check(WebPackageCacheService.GetContentType("a.svg") == "image/svg+xml", "SVG MIME type mismatch.");
            Check(WebPackageCacheService.GetContentType("a.unknownext") == "application/octet-stream", "Unknown MIME fallback mismatch.");

            Check(WebPackageCacheService.TryParseByteRange("bytes=0-99", 1000, out var s1, out var e1) && s1 == 0 && e1 == 99,
                "Explicit byte range should parse.");
            Check(WebPackageCacheService.TryParseByteRange("bytes=500-", 1000, out var s2, out var e2) && s2 == 500 && e2 == 999,
                "Open-ended byte range should parse.");
            Check(WebPackageCacheService.TryParseByteRange("bytes=-200", 1000, out var s3, out var e3) && s3 == 800 && e3 == 999,
                "Suffix byte range should parse.");
            Check(!WebPackageCacheService.TryParseByteRange("bytes=0-10, 20-30", 1000, out _, out _),
                "Multi-range header should be rejected to fall back to 200.");
            Check(!WebPackageCacheService.TryParseByteRange("bytes=1000-1005", 1000, out _, out _),
                "Out-of-bounds start should be rejected.");
        });

        run("WebView2SecurityState displays friendly local host and still warns on external navigation", () =>
        {
            var nodeId = Guid.NewGuid();
            var localUri1 = WebView2ComponentSettings.BuildLocalPackageEntryUri(nodeId, "index.html")!;
            var localUri2 = WebView2ComponentSettings.BuildLocalPackageEntryUri(nodeId, "sub/page.html")!;
            var state = new WebView2SecurityState();

            state.UpdateAddress(localUri1, WebView2ComponentSettings.FormatLocalDisplayHost("aurora.zip"));
            Check(state.CurrentHost == "本地网页（aurora.zip）", "Local package should show friendly host label.");
            Check(state.OnPointerEnteredOrPressed(), "First pointer enter into local interactive WebView should show warning.");
            Check(state.AcknowledgeInteractionWarning(), "Acknowledging local origin should dismiss warning.");

            state.UpdateAddress(localUri2, WebView2ComponentSettings.FormatLocalDisplayHost("aurora.zip"));
            Check(!state.IsInteractionWarningVisible && !state.OnPointerEnteredOrPressed(),
                "Navigating within the same local package should stay acknowledged.");

            state.UpdateAddress(new Uri("https://external.example.com/phish"));
            Check(state.CurrentHost == "external.example.com", "External navigation should show real host.");
            Check(state.IsInteractionWarningVisible, "Navigating from local package to external site must re-trigger warning.");
        });

        await runAsync("Local WebView2 ZIP blob survives .omls export/import and resolves under regenerated NodeId", async () =>
        {
            var root = ApplicationData.Current.LocalFolder.Path;
            using var settings = new SettingsService(NullLogger<SettingsService>.Instance, Path.Combine(root, "Settings.json"));
            using var scenes = new SceneService(settings, NullLogger<SceneService>.Instance, root);
            scenes.Initialize();
            var storage = new SceneBlobStorageService(scenes);

            var scene = scenes.Create("本地网页场景");
            var zipBytes = CreateZipBytes(
                ("project.json", """{"type":"web","file":"main.html","title":"TestWP"}"""),
                ("main.html", "<html><body>TestWP</body></html>"));
            string blobId;
            using (var zipStream = new MemoryStream(zipBytes))
            {
                blobId = await storage.ImportAsync(scene.SceneId, zipStream);
            }

            var webComponent = new ComponentSettings
            {
                Id = WebView2Component.Id,
                Name = "本地壁纸",
                Settings = new WebView2ComponentSettings
                {
                    SourceMode = WebView2SourceMode.LocalPackage,
                    PackageBlobId = blobId,
                    PackageFileName = "testwp.zip",
                    EntryFile = "main.html"
                }
            };
            scene.Layers.Add(new LayerSettings { Name = "L1", Children = { webComponent } });
            scenes.QueueSave(scene);
            scenes.FlushPending();

            using var packageBuffer = new MemoryStream();
            await scenes.ExportAsync(scene.SceneId, packageBuffer);
            packageBuffer.Position = 0;

            var imported = await scenes.ImportAsync(packageBuffer);
            var importedComponent = imported.Layers.SelectMany(l => l.Children).First(c => c.Id == WebView2Component.Id);
            Check(importedComponent.NodeId != webComponent.NodeId, "Imported scene should regenerate component NodeId.");
            var importedWebSettings = (WebView2ComponentSettings)importedComponent.Settings!;
            Check(importedWebSettings.SourceMode == WebView2SourceMode.LocalPackage
                && importedWebSettings.PackageBlobId == blobId
                && importedWebSettings.EntryFile == "main.html",
                "Imported local web settings should be preserved.");

            var importedZipPath = storage.GetBlobFilePath(imported.SceneId, importedWebSettings.PackageBlobId);
            Check(!string.IsNullOrEmpty(importedZipPath) && File.Exists(importedZipPath),
                "Imported scene must contain the ZIP blob file.");

            var cache = new WebPackageCacheService(Path.Combine(ApplicationData.Current.TemporaryFolder.Path, "wvc-import"));
            var extracted = await cache.EnsureExtractedAsync(importedZipPath!, blobId, importedWebSettings.EntryFile);
            Check(extracted != null && File.ReadAllText(extracted.FilePath).Contains("TestWP", StringComparison.Ordinal),
                "Imported scene ZIP blob should extract and serve its entry file.");
        });
    }

    private static byte[] CreateZipBytes(params (string Path, string Content)[] entries)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            foreach (var (path, content) in entries)
            {
                var entry = archive.CreateEntry(path);
                using var writer = new StreamWriter(entry.Open(), utf8NoBom);
                writer.Write(content);
            }
        }

        return ms.ToArray();
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
