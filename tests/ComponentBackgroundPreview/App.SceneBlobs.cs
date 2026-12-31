using System.Diagnostics;
using System.IO.Compression;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using OhMyLockScreen.Core.Helpers;
using OhMyLockScreen.Core.Helpers.Serialization;
using OhMyLockScreen.Controls.Components;
using OhMyLockScreen.Helpers.UI;
using OhMyLockScreen.Models.Features.Appearance;
using OhMyLockScreen.Models.Features.Layout;
using OhMyLockScreen.Models.Scene;
using OhMyLockScreen.Services;
using OhMyLockScreen.Services.FeatureHost;
using OhMyLockScreen.Services.Features.Appearance;
using OhMyLockScreen.Services.Features.Layout;
using OhMyLockScreen.Services.Scene;
using OhMyLockScreen.Services.WebView;
using OhMyLockScreen.Core;
using OhMyLockScreen.Shared.Abstractions.Controls.Scene;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Abstractions.Services.FeatureHost;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using OhMyLockScreen.Shared.Controls.Scene;
using OhMyLockScreen.Shared.Controls.UI;
using OhMyLockScreen.Shared.Extensions.FeatureHost;
using OhMyLockScreen.Shared.Extensions.Scene;
using OhMyLockScreen.Shared.Helpers.UI;
using OhMyLockScreen.Shared.Models.FeatureHost;
using OhMyLockScreen.Shared.Models.Scene;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Automation.Peers;
using Windows.UI.Xaml.Automation.Provider;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Data;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;

namespace ComponentBackgroundPreview;

public sealed partial class App
{
    private void LaunchSceneBlobPreview(bool automaticPreview = false)
    {
        var root = new StackPanel { Children = { _status }, Tag = automaticPreview };
        root.Loaded += VerifySceneBlobsAsync;
        Window.Current.Content = root;
        Window.Current.Activate();
    }

    private async void VerifySceneBlobsAsync(object sender, RoutedEventArgs args)
    {
        var root = (StackPanel)sender;
        var automaticPreview = root.Tag is true;
        root.Loaded -= VerifySceneBlobsAsync;
        var data = ApplicationData.Current.LocalFolder.Path;
        try
        {
            AutoJsonPolymorphicRegistrationHelper.DiscoverAndRegisterForAssembly(typeof(SceneSettings).Assembly);
            AutoJsonPolymorphicRegistrationHelper.DiscoverAndRegisterForAssembly(typeof(App).Assembly);
            using var settings = new SettingsService(NullLogger<SettingsService>.Instance, Path.Combine(data, "BlobPreviewSettings.json"));
            using var scenes = new SceneService(settings, NullLogger<SceneService>.Instance, data);
            // 隔离包与主应用的程序集名不同，直接用本包的模型创建测试场景。
            var scene = new SceneSettings { SceneId = new Guid("8c22dd43-3a14-428c-b256-27c54a252d38") };
            var other = new SceneSettings { SceneId = new Guid("7d33f588-cf09-4aae-9acd-f1e7ac390758") };
            foreach (var seed in new[] { scene, other })
            {
                var directory = Directory.CreateDirectory(Path.Combine(scenes.ScenesPath, seed.SceneId.ToString("N")));
                ConfigureFileHelper.SaveConfig(Path.Combine(directory.FullName, "scene.json"), seed);
            }
            scenes.Initialize();
            var storage = new SceneBlobStorageService(scenes);
            IAppHost.Host = new HostBuilder().ConfigureServices(services =>
            {
                services.AddLogging();
                services.AddSingleton<ISceneBlobStorageService>(storage);
                services.AddSingleton<IComponentsService, ComponentsService>();
                services.AddSingleton<IFeatureService, FeatureService>();
                services.AddFeature<BackgroundFeature>();
                services.AddComponent<ContainerComponent>();
                services.AddComponent<TextComponent>();
                services.AddFeature<LayoutFeature>();
                services.AddFeature<TransformFeature>();
                services.AddFeature<CameraFeature>();
                services.AddFeature<Transform3DFeature>();
                services.AddSingleton(new WebPackageCacheService(Path.Combine(ApplicationData.Current.TemporaryFolder.Path, "wvc")));
                services.AddComponent<WebView2Component>();
            }).Build();

            if (automaticPreview)
            {
                await VerifyAutomaticPreviewsAsync(root, scenes, storage, scene);
                return;
            }

            var image = await StorageFile.GetFileFromApplicationUriAsync(
                new Uri("ms-appx:///OhMyLockScreen.Shared/Assets/Media/PreviewCover.png"));
            var converter = new SceneBlobUriConverter(storage, scene.SceneId);
            var picker = new BlobPicker
            {
                BlobUriConverter = converter,
                FileTypes = [".png"],
                SelectFileAsync = () => Task.FromResult<StorageFile?>(image),
                ValidateAsync = async uri => { await SceneImageDecoder.ReadSizeAsync(uri); }
            };
            picker.SetBinding(BlobPicker.BlobIdProperty, new Binding
            {
                Source = scene.Background,
                Path = new PropertyPath(nameof(BackgroundSettings.BlobId)),
                Mode = BindingMode.TwoWay
            });
            var picked = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var publishCount = 0;
            picker.BlobPicked += (_, name) =>
            {
                publishCount++;
                picked.TrySetResult(name);
            };
            picker.PickFailed += (_, error) => picked.TrySetException(error);
            root.Children.Add(picker);
            await Task.Delay(100);
            var button = FindDropVisual<Button>(picker)!;
            var invoker = (IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke);
            invoker.Invoke();
            await picked.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var blobId = picker.BlobId!;
            Check(blobId.Length == 64 && scene.Background.BlobId == blobId, "Blob picker writes through its native two-way binding");
            var blobUri = converter.Resolve(blobId)!;
            var generated = (OhMyLockScreen.Shared.Controls.Editing.GeneratedFeatureSettingsControl)
                ((DataTemplate)Resources["GeneratedBlobFixture"]).LoadContent();
            var file = new PreviewFileSettings();
            generated.DataContext = file;
            generated.BlobUriConverter = converter;
            root.Children.Add(generated);
            await Task.Delay(150);
            var generatedPicker = FindDropVisual<BlobPicker>(generated)!;
            Check(generatedPicker.FileTypes.SequenceEqual([".png"]) && generatedPicker.BlobUriConverter == converter,
                "Generated picker uses the current scene and declared file types");
            generatedPicker.SelectFileAsync = () => Task.FromResult<StorageFile?>(image);
            var imported = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            generatedPicker.BlobPicked += (_, _) => imported.TrySetResult();
            generatedPicker.PickFailed += (_, error) => imported.TrySetException(error);
            var browse = new ButtonAutomationPeer(FindDropVisual<Button>(generatedPicker)!);
            var import = (IInvokeProvider)browse.GetPattern(PatternInterface.Invoke);
            import.Invoke();
            await imported.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Check(file.Image == blobId, "Generated picker writes the imported blob ID");
            generatedPicker.SelectFileAsync = () => Task.FromResult<StorageFile?>(null);
            import.Invoke();
            await Task.Delay(100);
            Check(file.Image == blobId, "Cancelling a generated picker preserves the previous selection");
            root.Children.Remove(generated);
            var size = await SceneImageDecoder.ReadSizeAsync(blobUri);
            Check(size.Width > 0 && size.Height > 0, "WinRT decodes the file at an extensionless app-data URI");

            var originalBrush = new ImageBrush { Stretch = Stretch.Fill };
            var editor = new BrushEditControl { Brush = originalBrush, BlobUriConverter = converter };
            root.Children.Add(editor);
            await Task.Delay(100);
            editor.OpenEditor();
            await WaitRenderFramesAsync(2);
            var imagePicker = (BlobPicker)editor.FindName("ImagePicker");
            imagePicker.SelectFileAsync = () => Task.FromResult<StorageFile?>(image);
            var brushPicked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            imagePicker.BlobPicked += (_, _) => brushPicked.TrySetResult();
            imagePicker.PickFailed += (_, error) => brushPicked.TrySetException(error);
            var imageButton = FindDropVisual<Button>(imagePicker)!;
            ((IInvokeProvider)new ButtonAutomationPeer(imageButton).GetPattern(PatternInterface.Invoke)).Invoke();
            await brushPicked.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var brush = (ImageBrush)editor.Brush!;
            Check(SceneImageBrush.GetBlobId(brush) == blobId && !ReferenceEquals(brush, originalBrush)
                && brush.Stretch == Stretch.Fill, "The brush editor replaces the configured brush and preserves its styling");
            editor.CloseEditor();
            root.Children.Remove(editor);
            var child = new ComponentSettings
            {
                Id = TextComponent.Id,
                Settings = new TextComponentSettings(),
                Features = [new FeatureInfo
                {
                    Id = "omls.features.appearance.background",
                    Settings = new BackgroundFeatureSettings { Background = brush }
                }]
            };
            scene.Layers = [new LayerSettings
            {
                Kind = LayoutKind.Grid,
                Children = [new ComponentSettings
                {
                    Id = ContainerComponent.Id,
                    Settings = new ContainerComponentSettings { Children = { child } }
                }]
            }];
            var surface = new ScenePresenter { Scene = scene, Width = 400, Height = 240 };
            root.Children.Add(surface);
            ComponentPresenter? nested = null;
            BitmapImage? bitmap = null;
            for (var attempt = 0; attempt < 40 && bitmap?.PixelWidth is null or 0; attempt++)
            {
                await Task.Delay(50);
                nested = Descendants(surface).OfType<ComponentPresenter>().SingleOrDefault(item => ReferenceEquals(item.Settings, child));
                bitmap = nested != null && nested.Decorators.TryGetShared<Border>(DecoratorKeys.Border, out var nestedBorder)
                    ? (nestedBorder.Background as ImageBrush)?.ImageSource as BitmapImage
                    : null;
            }
            Check(nested?.Content is TextComponent text && text.BlobUriConverter?.Resolve(blobId) == blobUri,
                "A nested component receives its scene converter");
            Check(bitmap?.PixelWidth > 0 && bitmap.UriSource == blobUri && brush.ImageSource == null,
                "XAML renders the extensionless URI from a runtime copy of the configured brush");
            root.Children.Remove(surface);

            var pending = new TaskCompletionSource<StorageFile?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var selecting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            picker.SelectFileAsync = () =>
            {
                selecting.TrySetResult();
                return pending.Task;
            };
            invoker.Invoke();
            await selecting.Task.WaitAsync(TimeSpan.FromSeconds(5));
            picker.BlobUriConverter = new SceneBlobUriConverter(storage, other.SceneId);
            pending.SetResult(image);
            for (var attempt = 0; attempt < 40 && !button.IsEnabled; attempt++)
            {
                await Task.Delay(50);
            }
            Check(button.IsEnabled && publishCount == 1 && scene.Background.BlobId == blobId && storage.GetBlobUri(other.SceneId, blobId) == null,
                "A picker completion is discarded after changing scenes");
            root.Children.Remove(picker);
        }
        catch (Exception exception)
        {
            _report.Add("FAIL: " + exception);
        }
        finally
        {
            _status.Text = string.Join(Environment.NewLine, _report);
            File.WriteAllLines(Path.Combine(data, automaticPreview ? "auto-preview-report.txt" : "scene-blobs-report.txt"), _report);
        }
    }

    private sealed record PreviewLoadState(Task<bool> LoadCompletion, TimeSpan ScreenshotDelay) : IComponentLoadState;

    private async Task VerifyComponentWaitAsync()
    {
        var first = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var waiting = SceneScreenshotCapture.WaitForComponentsAsync(
            [
                new PreviewLoadState(first.Task, TimeSpan.Zero),
                new PreviewLoadState(second.Task, TimeSpan.FromSeconds(5))
            ], default);
        first.SetResult(true);
        await Task.Yield();
        Check(!waiting.IsCompleted, "A second component can keep the capture pending");
        second.SetResult(false);
        await waiting.WaitAsync(TimeSpan.FromSeconds(1));
        Check(waiting.IsCompletedSuccessfully, "Failed components do not add a rendering delay");

        using var cancellation = new CancellationTokenSource();
        var delayed = SceneScreenshotCapture.WaitForComponentsAsync(
            [new PreviewLoadState(Task.FromResult(true), TimeSpan.FromSeconds(5))], cancellation.Token);
        Check(!delayed.IsCompleted, "A successful non-web component can request extra rendering time");
        cancellation.Cancel();
        try
        {
            await delayed.WaitAsync(TimeSpan.FromSeconds(1));
            Check(false, "The rendering delay should have been canceled");
        }
        catch (OperationCanceledException)
        {
            Check(delayed.IsCanceled, "The component rendering delay honors capture cancellation");
        }
    }

    private async Task VerifyAutomaticPreviewsAsync(
        Panel root,
        SceneService scenes,
        SceneBlobStorageService storage,
        SceneSettings scene)
    {
        await VerifyComponentWaitAsync();
        var host = (Canvas)((DataTemplate)Resources["PreviewCaptureHost"]).LoadContent();
        root.Children.Add(host);
        async Task<byte[]> CaptureAsync(bool publish = false, bool forMcp = false)
        {
            var result = forMcp
                ? await SceneScreenshotCapture.CapturePngBytesAsync(scene, null, host, 1280, 720, 1280, 720)
                : await SceneScreenshotCapture.Capture16By9PngAsync(scene, null, host, storage, default);
            if (publish)
            {
                var request = scenes.GetPendingPreviews().Single(item => item.SceneId == scene.SceneId);
                Check(await scenes.PublishPreviewAsync(request, result.PngBytes, default), "The actual PNG was published");
                var uri = storage.GetPreviewImageUri(scene.SceneId, null)!;
                var bitmap = new BitmapImage();
                using var file = await (await StorageFile.GetFileFromApplicationUriAsync(uri)).OpenReadAsync();
                await bitmap.SetSourceAsync(file);
                Check(bitmap.PixelWidth == 1280 && bitmap.PixelHeight == 720, "XAML can decode the local preview URI");
            }

            return await ReadPixelsAsync(result.PngBytes);
        }

        async Task<byte[]> ReadPixelsAsync(byte[] bytes)
        {
            using var stream = new MemoryStream(bytes);
            using var input = stream.AsRandomAccessStream();
            var decoder = await BitmapDecoder.CreateAsync(input);
            Check(decoder.PixelWidth == 1280 && decoder.PixelHeight == 720 && host.Children.Count == 0,
                $"{scene.Background.Mode} capture produces a 1280x720 PNG and releases its presenter");
            var pixels = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                new BitmapTransform(), ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
            return pixels.DetachPixelData();
        }

        scene.Background.Mode = BackgroundMode.Image;
        var wallpaper = await CaptureAsync();
        var center = (360 * 1280 + 640) * 4;
        Check(wallpaper[center + 3] == 255, "The system wallpaper is ready before capture");

        using var stripes = new MemoryStream(await CreateStripedPngBytesAsync(1920, 1080, horizontal: true));
        scene.Background.ImageBlobId = await storage.ImportAsync(scene.SceneId, stripes);
        scenes.QueueSave(scene);
        scenes.FlushPending();
        var image = await CaptureAsync(publish: true);
        Check(image[center + 1] > 240 && image[center] < 15 && image[center + 2] < 15,
            "The hidden host captures the center stripe of a custom wallpaper");
        scene.Layers = [new LayerSettings
        {
            Children = [new ComponentSettings { Id = TextComponent.Id, Settings = new TextComponentSettings() }]
        }];
        var withComponents = await CaptureAsync();
        Check(!image.SequenceEqual(withComponents), "The rendered preview includes the text component");

        scene.Features.Add(new FeatureInfo
        {
            Id = CameraFeatureSettings.FeatureId,
            Settings = new CameraFeatureSettings { Depth = 2400 }
        });
        scene.Layers[0].Features.Add(new FeatureInfo
        {
            Id = "omls.features.appearance.background",
            Settings = new BackgroundFeatureSettings { Background = new SolidColorBrush(Windows.UI.Colors.White) }
        });
        scene.Layers[0].Features.Add(new FeatureInfo
        {
            Id = Transform3DFeatureSettings.FeatureId,
            Settings = new Transform3DFeatureSettings { TranslateZ = -1200 }
        });
        var layer = scene.Layers[0];
        var background = layer.Features[0].GetSettings<BackgroundFeatureSettings>();
        layer.SetTemporaryValue(LayerSettings.IsVisibleProperty, false);
        background.SetTemporaryValue(BackgroundFeatureSettings.BackgroundProperty, null);
        var copy = ConfigureFileHelper.CopyObject(layer);
        Check(copy.IsVisible && !copy.HasTemporaryValues && copy.NodeId == layer.NodeId
            && copy.Features[0].GetSettings<BackgroundFeatureSettings>().Background is SolidColorBrush
            && !layer.IsVisible && background.Background == null,
            "Snapshot preserves the base brush and visibility while live overrides include an explicit null");
        foreach (var forMcp in new[] { false, true })
        {
            var projected = await CaptureAsync(forMcp: forMcp);
            // 投影后白色图层占画幅的 2/3，左侧 1/6 露出红色壁纸。
            var edge = 1280 / 6;
            var red = (360 * 1280 + edge - 4) * 4;
            var white = (360 * 1280 + edge + 4) * 4;
            Check(projected[red] < 15 && projected[red + 2] > 240
                && projected[white] > 240 && projected[white + 1] > 240 && projected[white + 2] > 240,
                $"{(forMcp ? "MCP" : "Automatic preview")} preserves the camera projection and ignores temporary layer overrides");
        }

        var liveFrame = (Border)((DataTemplate)Resources["SceneCaptureTemplate"]).LoadContent();
        var manualId = await SceneScreenshotCapture.Capture16By9Async(scene, (ScenePresenter)liveFrame.Child, host, storage);
        var manualBytes = File.ReadAllBytes(storage.GetBlobFilePath(scene.SceneId, manualId)!);
        var manual = await DecodeBitmapFromBytesAsync(manualBytes);
        Check(manual.PixelWidth == 1280 && manual.PixelHeight == 720 && host.Children.Count == 0,
            "Manual 16:9 capture saves a scene with a camera and releases the presenter");
        var manualPixels = await ReadPixelsAsync(manualBytes);
        Check(manualPixels[center] > 240 && manualPixels[center + 1] > 240 && manualPixels[center + 2] > 240
            && !layer.IsVisible && background.Background == null,
            "Manual 16:9 captures the white base layer without mutating the live object");
        background.ClearTemporaryValue(BackgroundFeatureSettings.BackgroundProperty);
        layer.ClearTemporaryValue(LayerSettings.IsVisibleProperty);
        scene.Layers[0].Features.Clear();
        scene.Features.Clear();

        scene.Layers[0].Features.Add(new FeatureInfo
        {
            Id = "omls.features.layout.transform",
            Settings = new TransformFeatureSettings { TranslateX = SceneScreenshotCapture.DefaultLogicalWidth }
        });
        var outside = await CaptureAsync();
        // 跳过色带交界处的插值像素，检查分界线两侧和画幅右缘。
        var boundary = 1280 * 2 / 3;
        var green = (360 * 1280 + boundary - 2) * 4;
        var blue = (360 * 1280 + boundary + 2) * 4;
        var right = (360 * 1280 + 1279) * 4;
        Check(outside[green + 1] > 240 && outside[blue] > 240 && outside[right] > 240 && outside[right + 3] == 255,
            "A layer beyond the right edge does not widen the captured scene");

        scene.Layers = [];
        var video = await StorageFile.GetFileFromApplicationUriAsync(new Uri("ms-appx:///TestVideo.mp4"));
        using var source = await video.OpenStreamForReadAsync();
        scene.Background.BlobId = await storage.ImportAsync(scene.SceneId, source);
        scene.Background.Mode = BackgroundMode.Video;
        scene.Background.EnableSound = true;
        var frame = await CaptureAsync();
        Check(frame[center + 3] == 255 && !frame.SequenceEqual(wallpaper),
            "A video blob yields a frame distinct from the system wallpaper without a live player");

        scene.Background.Mode = BackgroundMode.Image;
        using var package = new MemoryStream();
        using (var zip = new ZipArchive(package, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var writer = new StreamWriter(zip.CreateEntry("index.html").Open());
            writer.Write("""
                <!doctype html><body style="background:black">
                <script>window.onload = () => setTimeout(() => document.body.style.background = '#ff00ff', 250)</script>
                """);
        }
        package.Position = 0;
        var web = new ComponentSettings
        {
            Id = WebView2Component.Id,
            Settings = new WebView2ComponentSettings
            {
                SourceMode = WebView2SourceMode.LocalPackage,
                PackageBlobId = await storage.ImportAsync(scene.SceneId, package),
                EntryFile = "index.html"
            },
            Features = [new FeatureInfo
            {
                Id = "omls.features.layout.layout",
                Settings = new LayoutFeatureSettings
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Stretch
                }
            }]
        };
        scene.Layers = [new LayerSettings { Kind = LayoutKind.Grid, Children = [web] }];
        foreach (var forMcp in new[] { false, true })
        {
            var mode = forMcp ? "MCP" : "Automatic preview";
            var elapsed = Stopwatch.StartNew();
            var webImage = await CaptureAsync(forMcp: forMcp);
            Check(elapsed.ElapsedMilliseconds >= 500, $"{mode} waits for WebView2 navigation and rendering ({elapsed.ElapsedMilliseconds} ms)");
            Check(webImage[center] > 235 && webImage[center + 1] < 20 && webImage[center + 2] > 235,
                $"{mode} captures delayed web content (BGR {webImage[center]}, {webImage[center + 1]}, {webImage[center + 2]})");
        }

        using var cancellation = new CancellationTokenSource();
        var interrupted = SceneScreenshotCapture.Capture16By9PngAsync(scene, null, host, storage, cancellation.Token);
        await WaitRenderFramesAsync(3);
        Check(!interrupted.IsCompleted && host.Children.Count == 1, "Web capture is pending when leaving the page");
        cancellation.Cancel();
        try
        {
            await interrupted.WaitAsync(TimeSpan.FromSeconds(1));
            Check(false, "Capture should have been canceled");
        }
        catch (OperationCanceledException)
        {
            Check(host.Children.Count == 0, "Interrupted capture releases its presenter");
        }
        root.Children.Remove(host);
    }
}
