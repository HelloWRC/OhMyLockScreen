using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Jint;
using Microsoft.Extensions.Logging.Abstractions;
using OhMyLockScreen.Controls.Components;
using OhMyLockScreen.Helpers.UI;
using OhMyLockScreen.Models.Scene;
using OhMyLockScreen.Services;
using OhMyLockScreen.Services.Scene;
using OhMyLockScreen.Services.WebView;
using OhMyLockScreen.Shared.Helpers;
using OhMyLockScreen.Shared.Helpers.Serialization;
using OhMyLockScreen.Shared.Models.Audio;
using OhMyLockScreen.Shared.Models.Media;
using OhMyLockScreen.Shared.Models.Scene;
using OhMyLockScreen.ViewModels;
using Windows.Storage;
using Windows.UI;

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

        run("WebView2ComponentSettings persists Wallpaper Engine options, notifies ObservableSettingsGraph, and validates virtual blob paths", () =>
        {
            var settings = new WebView2ComponentSettings
            {
                SourceMode = WebView2SourceMode.LocalPackage,
                WallpaperEngineFpsLimit = 999
            };
            Check(settings.WallpaperEngineLifecycleMode == WallpaperEngineLifecycleMode.Screensaver,
                "Wallpaper Engine lifecycle mode must default to Screensaver.");
            Check(settings.WallpaperEngineFpsLimit == WebView2ComponentSettings.MaxWallpaperEngineFpsLimit,
                "FPS limit must clamp to max bound.");

            var graphChangeCount = 0;
            using var graph = new ObservableSettingsGraph(settings, (_, _, _) => graphChangeCount++);

            settings.WallpaperEngineLifecycleMode = WallpaperEngineLifecycleMode.Wallpaper;
            settings.WallpaperEngineFpsLimit = 45;
            settings.WallpaperEngineLanguage = "zh-chs";
            using (var doc = JsonDocument.Parse("2.5"))
            {
                settings.SetWallpaperEngineProperty("speed", doc.RootElement);
            }

            var blobId = new string('b', 64);
            settings.SetWallpaperEngineFileProperty("bgimage", blobId, "my photo.png");
            Check(graphChangeCount >= 5, "ObservableSettingsGraph must observe all Wallpaper Engine property mutations.");

            using var buffer = new MemoryStream();
            ConfigureFileHelper.SaveConfig(buffer, settings);
            buffer.Position = 0;
            var reloaded = ConfigureFileHelper.LoadConfigUnWrapped<WebView2ComponentSettings>(buffer);
            Check(reloaded.WallpaperEngineLifecycleMode == WallpaperEngineLifecycleMode.Wallpaper
                && reloaded.WallpaperEngineFpsLimit == 45
                && reloaded.WallpaperEngineLanguage == "zh-chs"
                && reloaded.WallpaperEngineProperties!["speed"].GetDouble() == 2.5
                && reloaded.WallpaperEngineFileProperties!["bgimage"].BlobId == blobId
                && reloaded.WallpaperEngineFileProperties["bgimage"].FileName == "my photo.png",
                "Wallpaper Engine settings must survive JSON round-trip.");

            var virtualProp = WebView2ComponentSettings.BuildVirtualBlobPropertyValue(blobId, "my photo.png");
            Check(virtualProp == $"__omls_blob__/{blobId}/my%20photo.png", "Virtual blob value must URL-encode file name.");
            Check(WebView2ComponentSettings.TryParseVirtualBlobPath($"__omls_blob__/{blobId}/my photo.png", out var parsedId, out var parsedName)
                && parsedId == blobId && parsedName == "my photo.png",
                "Valid virtual blob path should parse.");
            Check(!WebView2ComponentSettings.TryParseVirtualBlobPath("__omls_blob__/short/a.png", out _, out _),
                "Non-SHA256 virtual blob ID must be rejected.");
            Check(!WebView2ComponentSettings.TryParseVirtualBlobPath($"__omls_blob__/{blobId}/..", out _, out _),
                "Traversal segment in virtual blob path must be rejected.");
        });

        run("WebPackageArchiveInspector parses full Wallpaper Engine properties, sorting, localization, and supportsAudio", () =>
        {
            const string projectJson = """
                {
                  "title": "Synthwave",
                  "type": "web",
                  "file": "index.html",
                  "general": {
                    "supportsaudioprocessing": true,
                    "properties": {
                      "second_slider": { "type": "slider", "text": "user_speed", "order": 20, "min": 0, "max": 10, "fraction": true, "precision": 3, "value": 1.25 },
                      "first_toggle": { "type": "bool", "text": "user_enable", "order": 10, "value": true },
                      "style_combo": {
                        "type": "combo",
                        "text": "user_style",
                        "order": 30,
                        "condition": "first_toggle.value == true",
                        "value": "neon",
                        "options": [
                          { "label": "user_style_neon", "value": "neon" },
                          { "label": "user_style_retro", "value": "retro" }
                        ]
                      },
                      "adv_group": { "type": "group", "text": "Advanced", "order": 40 },
                      "custom_bg": { "type": "file", "fileType": "image", "text": "Background", "order": 41, "value": "" },
                      "adv_end": { "type": "groupend", "order": 42 }
                    },
                    "localization": {
                      "en-us": {
                        "user_speed": "Speed",
                        "user_enable": "**Enable** Effects",
                        "user_style": "Style",
                        "user_style_neon": "Neon",
                        "user_style_retro": "Retro"
                      },
                      "zh-chs": {
                        "user_speed": "速度",
                        "user_enable": "**启用**特效",
                        "user_style": "风格",
                        "user_style_neon": "霓虹",
                        "user_style_retro": "复古"
                      }
                    }
                  }
                }
                """;
            var zip = CreateZipBytes(("project.json", projectJson), ("index.html", "<html></html>"));
            using var ms = new MemoryStream(zip);
            var inspected = WebPackageArchiveInspector.Inspect(ms);
            var wp = inspected.WallpaperEngineProject!;
            Check(wp.SupportsAudioProcessing, "supportsaudioprocessing should be parsed.");
            Check(wp.PropertyDefinitions.Count == 6, "All 6 property/layout definitions should be parsed.");
            Check(wp.PropertyDefinitions[0].Key == "first_toggle"
                && wp.PropertyDefinitions[1].Key == "second_slider"
                && wp.PropertyDefinitions[2].Key == "style_combo",
                "Properties must be sorted by order.");
            Check(WallpaperEngineLanguageMapper.ResolveLocalizedText(wp, "zh-chs", "user_enable") == "启用特效",
                "Chinese localization and Markdown stripping should work.");
            Check(WallpaperEngineLanguageMapper.ResolveLocalizedText(wp, "ja-jp", "user_speed") == "Speed",
                "Missing language should fall back to en-us.");
            Check(WallpaperEngineLanguageMapper.ResolveLanguageCode(null, new CultureInfo("zh-CN")) == "zh-chs",
                "zh-CN must map to zh-chs.");
            Check(WallpaperEngineLanguageMapper.ResolveLanguageCode(null, new CultureInfo("zh-TW")) == "zh-cht",
                "zh-TW must map to zh-cht.");
            Check(WallpaperEngineLanguageMapper.ResolveLanguageCode(null, new CultureInfo("en-GB")) == "en-us",
                "en-GB must map to en-us.");
        });

        run("WallpaperEngineColorHelper and WallpaperEngineConditionEvaluator handle valid and invalid inputs", () =>
        {
            Check(WallpaperEngineColorHelper.TryParse("1 0.5 0", out var parsedColor)
                && parsedColor.R == 255 && parsedColor.G == 128 && parsedColor.B == 0,
                "Normalized RGB should convert to Color.");
            Check(WallpaperEngineColorHelper.FormatHex(parsedColor) == "#FF8000", "Hex formatting mismatch.");
            var roundTripped = WallpaperEngineColorHelper.FormatWallpaperColor(Color.FromArgb(255, 255, 0, 128));
            Check(WallpaperEngineColorHelper.TryParse(roundTripped, out var parsedBack)
                && parsedBack.R == 255 && parsedBack.G == 0 && parsedBack.B == 128,
                "Color format round-trip should preserve byte channels.");

            using var dTrue = JsonDocument.Parse("true");
            using var dNum = JsonDocument.Parse("5");
            using var dStr = JsonDocument.Parse("\"https://example.com/a,b\"");
            var map = new Dictionary<string, JsonElement>
            {
                ["showclock"] = dTrue.RootElement.Clone(),
                ["speed"] = dNum.RootElement.Clone(),
                ["url"] = dStr.RootElement.Clone()
            };

            Check(WallpaperEngineConditionEvaluator.Evaluate("showclock.value == true && speed.value > 2", map),
                "Compound boolean/numeric condition should evaluate true.");
            Check(!WallpaperEngineConditionEvaluator.Evaluate("showclock.value && speed.value < 2", map),
                "False numeric branch should evaluate false.");
            Check(WallpaperEngineConditionEvaluator.Evaluate("url.value.startsWith(\"https://\") && url.value.includes(\"example\")", map),
                "String methods should evaluate properly.");
            Check(WallpaperEngineConditionEvaluator.Evaluate("url.value.split(\",\").length == 2", map),
                "String split and length should evaluate properly.");
            Check(!WallpaperEngineConditionEvaluator.Evaluate("missing.value == true", map),
                "Missing property equality with true should evaluate false.");
            Check(WallpaperEngineConditionEvaluator.Evaluate("!missing.value", map),
                "Negated missing property should evaluate true.");
            Check(WallpaperEngineConditionEvaluator.Evaluate("window.alert(1)", map),
                "Disallowed globals/syntax errors must be ignored and keep property visible (true).");
        });

        run("WallpaperEngineAudioAdapter and WallpaperEngineMediaAdapter convert shared service snapshots accurately", () =>
        {
            var audioAdapter = new WallpaperEngineAudioAdapter();
            var powers = new float[2049];
            // 模拟正常音乐音量下的低频信号（原始单频段线性幅值 0.05）与中高频信号（原始线性幅值 0.01）。
            powers[10] = 0.0025f;
            powers[200] = 0.0001f;
            var now = DateTimeOffset.UtcNow;
            var snapshot = new AudioSpectrumSnapshot { IsAvailable = true, Power = powers, SampleRate = 48000, Timestamp = now };
            var arr = audioAdapter.BuildAudioArray(snapshot, TimeSpan.FromMilliseconds(200), now);
            Check(arr.Length == 128, "Audio array must have 128 elements.");
            Check(arr[0..64].SequenceEqual(arr[64..128]), "Left and right channels should mirror mono spectrum.");
            var bassPeak = arr[0..20].Max();
            var midHighPeak = arr[30..64].Max();
            Check(bassPeak is > 0.15 and < 0.40, $"Calibrated bass amplitude should sit in natural WE range (got {bassPeak}).");
            Check(midHighPeak is > 0.04 and < 0.20, $"Calibrated mid/high amplitude should remain visible without dB inflation (got {midHighPeak}).");

            // 线性比例验证：输入功率增至 4 倍（幅值 2 倍）时输出线性翻倍。
            var louderAdapter = new WallpaperEngineAudioAdapter();
            var louderPowers = new float[2049];
            louderPowers[10] = powers[10] * 4f;
            louderPowers[200] = powers[200] * 4f;
            var louderArr = louderAdapter.BuildAudioArray(
                new AudioSpectrumSnapshot { IsAvailable = true, Power = louderPowers, SampleRate = 48000, Timestamp = now },
                TimeSpan.FromMilliseconds(200),
                now);
            var ratio = louderArr[0..20].Max() / bassPeak;
            Check(ratio is > 1.9 and < 2.1, $"Output must scale linearly with signal amplitude (expected ~2.0x, got {ratio:F3}x).");

            double[] silent = [];
            for (var step = 0; step < 3; step++)
            {
                silent = audioAdapter.BuildAudioArray(AudioSpectrumSnapshot.Unavailable, TimeSpan.FromSeconds(1), now);
            }
            Check(silent.All(v => v == 0), "Sustained silence frames with unavailable audio should settle to zero.");

            var mediaAdapter = new WallpaperEngineMediaAdapter();
            var pngHeader = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00 };
            var playingState = new MediaState
            {
                HasSession = true,
                IsPlaying = true,
                PlaybackStatus = MediaPlaybackStatus.Playing,
                Title = "Song A",
                Artist = "Artist A",
                Subtitle = "Sub",
                AlbumTitle = "Album A",
                AlbumArtist = "Album Artist",
                Genres = "Pop、Electronic",
                PlaybackType = "Music",
                Cover = pngHeader,
                ThemeColor = 0xFF102030,
                StartTime = TimeSpan.Zero,
                EndTime = TimeSpan.FromSeconds(180),
                Position = TimeSpan.FromSeconds(42),
                LastUpdatedTime = now
            };
            var diff1 = mediaAdapter.ComputeDiff(playingState, now);
            Check(diff1.Properties != null && diff1.Properties.Title == "Song A"
                && diff1.Properties.Genres == "Pop, Electronic" && diff1.Properties.ContentType == "music",
                "Media properties should map cleanly.");
            Check(diff1.Playback != null && diff1.Playback.State == WallpaperEngineMediaAdapter.PlaybackPlaying,
                "Playing state should map to PLAYBACK_PLAYING (1).");
            Check(diff1.Thumbnail != null
                && diff1.Thumbnail.Thumbnail.StartsWith("data:image/png;base64,", StringComparison.Ordinal)
                && diff1.Thumbnail.PrimaryColor == "#102030"
                && diff1.Thumbnail.HighContrastColor == "#FFFFFF",
                "Thumbnail should emit PNG data URL and dark-background white contrast color.");
            Check(diff1.Timeline != null && diff1.Timeline.Position == 42 && diff1.Timeline.Duration == 180,
                "Timeline should report whole seconds.");

            var diffSame = mediaAdapter.ComputeDiff(playingState, now);
            Check(diffSame.Properties == null && diffSame.Thumbnail == null && diffSame.Playback == null && diffSame.Timeline == null,
                "Identical media snapshot must produce empty diff.");

            var diffEmpty = mediaAdapter.ComputeDiff(MediaState.Empty, now);
            Check(diffEmpty.Playback != null && diffEmpty.Playback.State == WallpaperEngineMediaAdapter.PlaybackStopped
                && diffEmpty.Thumbnail != null && diffEmpty.Thumbnail.Thumbnail == "data:image/png;base64,"
                && diffEmpty.Thumbnail.PrimaryColor == "#000000" && diffEmpty.Thumbnail.HighContrastColor == "#000000",
                "Empty session must emit STOPPED and WE-compliant empty thumbnail payload.");
        });

        run("WallpaperEngineShimScriptBuilder script executes cleanly in JS engine with full API and placeholders", () =>
        {
            var project = new WallpaperEngineProjectInfo(
                "Test",
                "project.json",
                "index.html",
                """{"speed":{"type":"slider","value":3}}""",
                SupportsAudioProcessing: true);
            var config = new WallpaperEngineRuntimeConfig(
                VirtualHost: "112233445566778899aabbccddeeff00.webview-component",
                LifecycleMode: WallpaperEngineLifecycleMode.Screensaver,
                FpsLimit: 48,
                LanguageCode: "zh-chs",
                InitiallyPaused: false,
                EffectivePropertiesJson: """{"speed":{"type":"slider","value":3}}""");

            var script = WallpaperEngineShimScriptBuilder.BuildInitScript(project, config);

            var engine = new Engine();
            engine.Execute("""
                var window = globalThis;
                var postedMessages = [];
                var messageHandlers = [];
                var timeouts = [];
                var loadHandlers = [];
                window.location = { origin: 'https://112233445566778899aabbccddeeff00.webview-component' };
                window.document = { readyState: 'complete', addEventListener: function() {} };
                window.addEventListener = function(name, fn) { if (name === 'load') loadHandlers.push(fn); };
                window.setTimeout = function(fn) { timeouts.push(fn); };
                window.chrome = {
                    webview: {
                        postMessage: function(msg) { postedMessages.push(msg); },
                        addEventListener: function(name, fn) { if (name === 'message') messageHandlers.push(fn); }
                    }
                };
                function flushTimers() {
                    while (timeouts.length > 0) {
                        var fn = timeouts.shift();
                        fn();
                    }
                }
                function deliverHostMessage(jsonText) {
                    var parsed = JSON.parse(jsonText);
                    for (var i = 0; i < messageHandlers.length; i++) {
                        messageHandlers[i]({ data: parsed });
                    }
                }
                """);

            engine.Execute(script);

            Check(engine.Evaluate("window.wallpaperGetUtilities().isScreensaver()").AsBoolean(),
                "isScreensaver() should return true in Screensaver mode.");
            Check(!engine.Evaluate("window.wallpaperGetUtilities().isWallpaper()").AsBoolean(),
                "isWallpaper() should return false in Screensaver mode.");
            Check(engine.Evaluate("window.wallpaperMediaIntegration.PLAYBACK_STOPPED").AsNumber() == 0
                && engine.Evaluate("window.wallpaperMediaIntegration.PLAYBACK_PLAYING").AsNumber() == 1
                && engine.Evaluate("window.wallpaperMediaIntegration.PLAYBACK_PAUSED").AsNumber() == 2,
                "wallpaperMediaIntegration constants must match WE spec.");

            engine.Execute("""
                var receivedGeneral = null;
                var receivedProps = null;
                var pausedStates = [];
                var receivedAudio = null;
                var receivedMediaTitle = null;
                var randomFileResult = 'unset';
                var cueDeviceCount = -1;

                window.wallpaperPropertyListener = {
                    applyGeneralProperties: function(p) { receivedGeneral = p; },
                    applyUserProperties: function(p) { receivedProps = p; },
                    setPaused: function(isPaused) { pausedStates.push(isPaused); }
                };
                window.wallpaperRegisterAudioListener(function(arr) { receivedAudio = arr; });
                window.wallpaperRegisterMediaPropertiesListener(function(ev) { receivedMediaTitle = ev.title; });
                window.wallpaperRequestRandomFileForProperty('dir1', function(k, path) { randomFileResult = k + ':' + path; });
                window.cue.getDeviceCount(function(c) { cueDeviceCount = c; });
                window.wpPlugins.led.setAllDevicesByImageData('', 1, 1);
                flushTimers();
                """);

            Check(engine.Evaluate("receivedGeneral.fps").AsNumber() == 48
                && engine.Evaluate("receivedGeneral.language").AsString() == "zh-chs",
                "Initial applyGeneralProperties should receive fps and language.");
            Check(engine.Evaluate("receivedProps.speed.value").AsNumber() == 3,
                "Initial applyUserProperties should receive effective properties.");
            Check(engine.Evaluate("randomFileResult").AsString() == "dir1:",
                "wallpaperRequestRandomFileForProperty placeholder should asynchronously return empty path.");
            Check(engine.Evaluate("cueDeviceCount").AsNumber() == 0,
                "window.cue.getDeviceCount placeholder should return 0.");

            var pauseMsg = WallpaperEngineShimScriptBuilder.BuildPausedMessage(true);
            var resumeMsg = WallpaperEngineShimScriptBuilder.BuildPausedMessage(false);
            var audioMsg = WallpaperEngineShimScriptBuilder.BuildAudioMessage([0.5, 0.25]);
            var mediaMsg = WallpaperEngineShimScriptBuilder.BuildMediaMessage(
                WallpaperEngineShimScriptBuilder.HostEventMediaProperties,
                new WallpaperEngineMediaPropertiesPayload("Track X", "Artist X", "", "", "", "", "music"));

            engine.Invoke("deliverHostMessage", pauseMsg);
            engine.Invoke("deliverHostMessage", audioMsg);
            Check(engine.Evaluate("receivedAudio === null").AsBoolean(),
                "Audio listener must be suppressed while wallpaper is paused.");

            engine.Invoke("deliverHostMessage", resumeMsg);
            engine.Invoke("deliverHostMessage", audioMsg);
            engine.Invoke("deliverHostMessage", mediaMsg);
            Check(engine.Evaluate("pausedStates.length === 2 && pausedStates[0] === true && pausedStates[1] === false").AsBoolean(),
                "setPaused should receive pause and resume transitions.");
            Check(engine.Evaluate("receivedAudio && receivedAudio.length === 2 && receivedAudio[0] === 0.5").AsBoolean(),
                "Audio listener should receive pushed array once resumed.");
            Check(engine.Evaluate("receivedMediaTitle").AsString() == "Track X",
                "Media properties listener should receive pushed media metadata.");
        });

        run("WallpaperEngineShimScriptBuilder defers initial properties, audio, and media until after window.onload completes", () =>
        {
            var project = new WallpaperEngineProjectInfo(
                "DeferredLoadTest",
                "project.json",
                "index.html",
                """{"speed":{"type":"slider","value":7}}""",
                SupportsAudioProcessing: true);
            var config = new WallpaperEngineRuntimeConfig(
                VirtualHost: "112233445566778899aabbccddeeff00.webview-component",
                LifecycleMode: WallpaperEngineLifecycleMode.Screensaver,
                FpsLimit: 60,
                LanguageCode: "zh-chs",
                InitiallyPaused: false,
                EffectivePropertiesJson: """{"speed":{"type":"slider","value":7}}""");

            var script = WallpaperEngineShimScriptBuilder.BuildInitScript(project, config);

            var engine = new Engine();
            engine.Execute("""
                var window = globalThis;
                var messageHandlers = [];
                var timeouts = [];
                var loadHandlers = [];
                window.location = { origin: 'https://112233445566778899aabbccddeeff00.webview-component' };
                window.document = { readyState: 'loading', addEventListener: function() {} };
                window.addEventListener = function(name, fn) { if (name === 'load') loadHandlers.push(fn); };
                window.setTimeout = function(fn) { timeouts.push(fn); };
                window.chrome = {
                    webview: {
                        postMessage: function() {},
                        addEventListener: function(name, fn) { if (name === 'message') messageHandlers.push(fn); }
                    }
                };
                function flushTimers() {
                    while (timeouts.length > 0) {
                        var fn = timeouts.shift();
                        fn();
                    }
                }
                function deliverHostMessage(jsonText) {
                    var parsed = JSON.parse(jsonText);
                    for (var i = 0; i < messageHandlers.length; i++) {
                        messageHandlers[i]({ data: parsed });
                    }
                }
                function fireWindowLoad() {
                    window.document.readyState = 'complete';
                    for (var i = 0; i < loadHandlers.length; i++) {
                        loadHandlers[i]();
                    }
                    if (typeof window.onload === 'function') {
                        window.onload();
                    }
                }
                """);

            engine.Execute(script);

            // 模拟壁纸在脚本解析期（window.onload 之前）注册监听，且 applyUserProperties / audioListener 依赖 window.onload 初始化的 canvas/createVector。
            engine.Execute("""
                var canvasInitialized = false;
                var appliedCount = 0;
                var appliedWhileCanvasReady = false;
                var audioCallsBeforeLoad = 0;
                var audioCallsAfterLoad = 0;
                var mediaTitle = '';

                window.wallpaperPropertyListener = {
                    applyUserProperties: function(props) {
                        appliedCount++;
                        if (!canvasInitialized) {
                            throw new Error('canvas not initialized yet');
                        }
                        if (props.speed && props.speed.value === 7) {
                            appliedWhileCanvasReady = true;
                        }
                    }
                };
                window.wallpaperRegisterAudioListener(function(arr) {
                    if (!canvasInitialized) {
                        audioCallsBeforeLoad++;
                    } else {
                        audioCallsAfterLoad++;
                    }
                });
                window.wallpaperRegisterMediaPropertiesListener(function(ev) {
                    mediaTitle = ev.title;
                });
                window.onload = function() {
                    canvasInitialized = true;
                };
                """);

            // 在 window.load 之前刷新定时器并投递音频/媒体消息，不得提前触发页面回调。
            var earlyAudio = WallpaperEngineShimScriptBuilder.BuildAudioMessage([0.2, 0.3]);
            var earlyMedia = WallpaperEngineShimScriptBuilder.BuildMediaMessage(
                WallpaperEngineShimScriptBuilder.HostEventMediaProperties,
                new WallpaperEngineMediaPropertiesPayload("EarlyTrack", "EarlyArtist", "", "", "", "", "music"));
            engine.Invoke("deliverHostMessage", earlyAudio);
            engine.Invoke("deliverHostMessage", earlyMedia);
            engine.Execute("flushTimers();");

            Check(engine.Evaluate("appliedCount").AsNumber() == 0,
                "applyUserProperties must NOT fire before window.load completes.");
            Check(engine.Evaluate("audioCallsBeforeLoad").AsNumber() == 0,
                "Audio listener must NOT fire before window.load completes.");
            Check(engine.Evaluate("mediaTitle").AsString() == string.Empty,
                "Media listener must NOT fire before window.load completes.");

            // 触发 window.load（先执行所有 load 监听与 window.onload，再在下一宏任务派发 WE 事件）。
            engine.Execute("fireWindowLoad();");
            Check(engine.Evaluate("appliedCount").AsNumber() == 0,
                "applyUserProperties should defer via macrotask until after window.onload completes.");
            engine.Execute("flushTimers();");

            Check(engine.Evaluate("appliedCount === 1 && appliedWhileCanvasReady === true").AsBoolean(),
                "applyUserProperties must execute once after window.onload with canvas ready.");
            Check(engine.Evaluate("mediaTitle").AsString() == "EarlyTrack",
                "Buffered media state arriving before load must flush right after load.");

            engine.Invoke("deliverHostMessage", earlyAudio);
            Check(engine.Evaluate("audioCallsAfterLoad").AsNumber() == 1,
                "Audio frames arriving after window.load must be delivered normally.");
        });

        run("WallpaperEngineSettingsViewModel manages grouping, condition visibility, localization, and reset", () =>
        {
            const string projectJson = """
                {
                  "title": "Clock",
                  "type": "web",
                  "file": "index.html",
                  "general": {
                    "properties": {
                      "showclock": { "type": "bool", "text": "user_show", "order": 1, "value": false },
                      "grp": { "type": "group", "text": "user_group", "order": 2 },
                      "format24": { "type": "bool", "text": "user_24h", "order": 3, "condition": "showclock.value == true", "value": true },
                      "grp_end": { "type": "groupend", "order": 4 },
                      "accent": { "type": "color", "text": "Accent", "order": 5, "value": "1 0 0" }
                    },
                    "localization": {
                      "en-us": { "user_show": "Show Clock", "user_group": "Clock Options", "user_24h": "24H" },
                      "zh-chs": { "user_show": "显示时钟", "user_group": "时钟选项", "user_24h": "24小时制" }
                    }
                  }
                }
                """;
            using var ms = new MemoryStream(CreateZipBytes(("project.json", projectJson), ("index.html", "<html></html>")));
            var project = WebPackageArchiveInspector.Inspect(ms).WallpaperEngineProject!;
            var settings = new WebView2ComponentSettings { WallpaperEngineLanguage = "zh-chs" };

            var vm = new WallpaperEngineSettingsViewModel();
            vm.Configure(settings, project, blobUriConverter: null);

            Check(vm.IsActive && vm.HasCustomProperties, "ViewModel should activate with custom properties.");
            Check(vm.Items.Count == 3 && vm.Items[1].Kind == WallpaperEnginePropertyKind.Group && vm.Items[1].Children.Count == 1,
                "Group should contain format24 child.");
            Check(vm.Items[0].Label == "显示时钟" && vm.Items[1].Label == "时钟选项",
                "Labels should localize to zh-chs.");
            Check(!vm.Items[1].IsConditionVisible && !vm.Items[1].Children[0].IsConditionVisible,
                "Conditional property and its group should hide when showclock is false.");

            vm.Items[0].BoolValue = true;
            Check(settings.WallpaperEngineProperties!["showclock"].GetBoolean(),
                "Toggling ViewModel bool should write back to settings.");
            Check(vm.Items[1].IsConditionVisible && vm.Items[1].Children[0].IsConditionVisible,
                "Enabling showclock should reveal conditional child and group.");

            vm.SelectedLanguageOption = vm.LanguageOptions.First(o => o.Code == "en-us");
            Check(vm.Items[0].Label == "Show Clock" && settings.WallpaperEngineLanguage == "en-us",
                "Switching language should update settings and re-localize labels.");

            vm.Items[2].ColorValue = Color.FromArgb(255, 0, 255, 0);
            Check(settings.WallpaperEngineProperties["accent"].GetString() == "0 1 0",
                "Changing color should write Wallpaper Engine RGB string.");

            vm.ResetCustomPropertiesCommand.Execute(null);
            Check(settings.WallpaperEngineProperties == null && !vm.Items[0].BoolValue && vm.Items[2].ColorHex == "#FF0000",
                "Reset should clear overrides and restore defaults.");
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
