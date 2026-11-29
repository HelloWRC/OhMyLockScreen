using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OhMyLockScreen.Services.FeatureHost;
using OhMyLockScreen.Shared;
using OhMyLockScreen.Shared.Abstractions.Services.FeatureHost;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using OhMyLockScreen.Shared.Controls.Scene;
using OhMyLockScreen.Shared.Models.Scene;
using OhMyLockScreen.Shared.Services.FeatureHost;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using Shape = Windows.UI.Xaml.Shapes.Shape;

namespace ComponentBackgroundPreview;

public sealed partial class App
{
    private async void LaunchStaticBackgroundPreview()
    {
        var local = ApplicationData.Current.LocalFolder.Path;
        var reportPath = Path.Combine(local, "static-background-report.txt");
        var blobDir = Path.Combine(local, "StaticBgTest");
        var lines = new List<string>();
        File.WriteAllText(reportPath, "RUNNING");

        void Record(bool passed, string message)
        {
            lines.Add((passed ? "PASS: " : "FAIL: ") + message);
            File.WriteAllLines(reportPath, lines);
        }

        try
        {
            Directory.CreateDirectory(blobDir);
            var storage = new LocalStaticBgBlobStorage(blobDir);

            IAppHost.Host = new HostBuilder().ConfigureServices(services =>
            {
                services.AddLogging();
                services.AddSingleton<FeatureRegistryService>();
                services.AddSingleton<IFeatureService, FeatureService>();
                services.AddSingleton<ISceneBlobStorageService>(storage);
            }).Build();

            var scene = new SceneSettings();
            scene.Background.ParallaxStrength = 0;

            var wideBytes = await CreateStripedPngBytesAsync(900, 300, horizontal: true);
            var tallBytes = await CreateStripedPngBytesAsync(300, 900, horizontal: false);
            string wideId;
            string tallId;
            await using (var wideStream = new MemoryStream(wideBytes))
            {
                wideId = await storage.ImportAsync(scene.SceneId, wideStream);
            }
            await using (var tallStream = new MemoryStream(tallBytes))
            {
                tallId = await storage.ImportAsync(scene.SceneId, tallStream);
            }

            var host = new Grid
            {
                Width = 1000,
                Height = 700,
                Background = new SolidColorBrush(Colors.Black)
            };
            Window.Current.Content = host;
            Window.Current.Activate();
            await WaitRenderFramesAsync(2);

            // Case 1: Default Stretch + wide 3:1 custom wallpaper
            {
                scene.Background.Mode = BackgroundMode.Image;
                scene.Background.ImageBlobId = wideId;
                var presenter = new ScenePresenter
                {
                    Width = 300,
                    Height = 300,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Scene = scene
                };
                host.Children.Add(presenter);
                var image = await RenderAndSampleAsync(presenter, 300, 300);
                var (allGreen, summary) = EvaluateSamples(image, IsStaticBgGreen);
                Record(allGreen, $"Case 1 (Stretch + wide 3:1): {summary}");
                host.Children.Remove(presenter);
            }

            // Case 2: Default Stretch + tall 1:3 custom wallpaper
            {
                scene.Background.Mode = BackgroundMode.Image;
                scene.Background.ImageBlobId = tallId;
                var presenter = new ScenePresenter
                {
                    Width = 300,
                    Height = 300,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Scene = scene
                };
                host.Children.Add(presenter);
                var image = await RenderAndSampleAsync(presenter, 300, 300);
                var (allGreen, summary) = EvaluateSamples(image, IsStaticBgGreen);
                Record(allGreen, $"Case 2 (Stretch + tall 1:3): {summary}");
                host.Children.Remove(presenter);
            }

            // Case 3: Fixed BackgroundViewportSize == viewport (wide 3:1 and tall 1:3)
            {
                scene.Background.Mode = BackgroundMode.Image;
                scene.Background.ImageBlobId = wideId;
                var presenter = new ScenePresenter
                {
                    Width = 300,
                    Height = 300,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    BackgroundViewportSize = new Size(300, 300),
                    Scene = scene
                };
                host.Children.Add(presenter);
                var wideImage = await RenderAndSampleAsync(presenter, 300, 300);
                var (wideGreen, wideSummary) = EvaluateSamples(wideImage, IsStaticBgGreen);

                scene.Background.ImageBlobId = tallId;
                var tallImage = await RenderAndSampleAsync(presenter, 300, 300);
                var (tallGreen, tallSummary) = EvaluateSamples(tallImage, IsStaticBgGreen);
                Record(wideGreen && tallGreen, $"Case 3 (Fixed 300x300): wide=[{wideSummary}], tall=[{tallSummary}]");
                host.Children.Remove(presenter);
            }

            // Case 4: Fixed BackgroundViewportSize > viewport (editor side panels open)
            {
                scene.Background.Mode = BackgroundMode.Image;
                scene.Background.ImageBlobId = wideId;
                var presenter = new ScenePresenter
                {
                    Width = 300,
                    Height = 300,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    BackgroundViewportSize = new Size(900, 300),
                    Scene = scene
                };
                host.Children.Add(presenter);
                var image = await RenderAndSampleAsync(presenter, 300, 300);
                var (allGreen, summary) = EvaluateSamples(image, IsStaticBgGreen);
                var wallpaperElement = (FrameworkElement)presenter.FindName("WallpaperImage");
                var viewportElement = (UIElement)presenter.FindName("BackgroundViewport");
                var origin = wallpaperElement.TransformToVisual(viewportElement).TransformPoint(new Point(0, 0));
                var originOk = Math.Abs(origin.X - (-300)) <= 1.0 && Math.Abs(origin.Y) <= 1.0;
                Record(allGreen && originOk,
                    $"Case 4 (Fixed 900x300 in 300x300): origin=({origin.X:F2},{origin.Y:F2}), samples=[{summary}]");
                host.Children.Remove(presenter);
            }

            // Case 5: Combined overflow (BackgroundViewportSize = 600x400 > 300x400 presenter, wide 3:1 wallpaper)
            {
                scene.Background.Mode = BackgroundMode.Image;
                scene.Background.ImageBlobId = wideId;
                var presenter = new ScenePresenter
                {
                    Width = 300,
                    Height = 400,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    BackgroundViewportSize = new Size(600, 400),
                    Scene = scene
                };
                host.Children.Add(presenter);
                var image = await RenderAndSampleAsync(presenter, 300, 400);
                var (allGreen, summary) = EvaluateSamples(image, IsStaticBgGreen);
                Record(allGreen, $"Case 5 (Fixed 600x400 in 300x400 + wide 3:1): {summary}");
                host.Children.Remove(presenter);
            }

            // Case 6: System background preview, mode-switch reuse, null transparency, and ImageFailed handling
            {
                var preloadedBitmap = await DecodeBitmapFromBytesAsync(wideBytes);
                scene.Background.Mode = BackgroundMode.None;
                scene.Background.ImageBlobId = null;
                var presenter = new ScenePresenter
                {
                    Width = 300,
                    Height = 300,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    ShowSystemBackgroundPreview = true,
                    Scene = scene
                };
                host.Children.Add(presenter);
                // Let initial asynchronous system lock-screen read settle before injecting the synthetic bitmap.
                await Task.Delay(250);
                presenter.SetPreloadedSystemWallpaper(preloadedBitmap);
                var previewImage = await RenderAndSampleAsync(presenter, 300, 300);
                var (previewGreen, previewSummary) = EvaluateSamples(previewImage, IsStaticBgGreen);

                scene.Background.Mode = BackgroundMode.Image;
                var wallpaperImage = await RenderAndSampleAsync(presenter, 300, 300);
                var (wallpaperGreen, wallpaperSummary) = EvaluateSamples(wallpaperImage, IsStaticBgGreen);

                presenter.ShowSystemBackgroundPreview = false;
                scene.Background.Mode = BackgroundMode.None;
                presenter.Background = new SolidColorBrush(Colors.Yellow);
                var transparentImage = await RenderAndSampleAsync(presenter, 300, 300);
                var (clearedYellow, clearedSummary) = EvaluateSamples(transparentImage, IsStaticBgYellow);

                string corruptId;
                await using (var corruptStream = new MemoryStream([1, 2, 3, 4]))
                {
                    corruptId = await storage.ImportAsync(scene.SceneId, corruptStream);
                }

                var failedCount = 0;
                var failedTcs = new TaskCompletionSource();
                void OnBackgroundFailed(object? sender, string message)
                {
                    failedCount++;
                    failedTcs.TrySetResult();
                }

                presenter.BackgroundFailed += OnBackgroundFailed;
                try
                {
                    scene.Background.Mode = BackgroundMode.Image;
                    scene.Background.ImageBlobId = corruptId;
                    presenter.UpdateLayout();
                    await WaitRenderFramesAsync(2);
                    await Task.WhenAny(failedTcs.Task, Task.Delay(2000));
                }
                finally
                {
                    presenter.BackgroundFailed -= OnBackgroundFailed;
                }

                var failedImage = await RenderAndSampleAsync(presenter, 300, 300);
                var (failedYellow, failedSummary) = EvaluateSamples(failedImage, IsStaticBgYellow);

                Record(previewGreen && wallpaperGreen && clearedYellow && failedCount == 1 && failedYellow,
                    $"Case 6 (System preview/reuse/clear/ImageFailed): preview=[{previewSummary}], imageMode=[{wallpaperSummary}], clearedYellow=[{clearedSummary}], failedCount={failedCount}, failedYellow=[{failedSummary}]");
                host.Children.Remove(presenter);
            }

            // Case 7: Fixed oversized BackgroundLayer centering
            {
                scene.Background.Mode = BackgroundMode.None;
                scene.Background.ImageBlobId = null;
                var presenter = new ScenePresenter
                {
                    Width = 300,
                    Height = 300,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    BackgroundViewportSize = new Size(900, 300),
                    Scene = scene
                };
                host.Children.Add(presenter);
                await WaitRenderFramesAsync(2);

                var backgroundLayer = (Grid)presenter.FindName("BackgroundLayer");
                var stripedGrid = new Grid
                {
                    ColumnDefinitions =
                    {
                        new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                        new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                        new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }
                    }
                };
                var redCol = new Border { Background = new SolidColorBrush(Colors.Red) };
                var greenCol = new Border { Background = new SolidColorBrush(Colors.Lime) };
                var blueCol = new Border { Background = new SolidColorBrush(Colors.Blue) };
                Grid.SetColumn(redCol, 0);
                Grid.SetColumn(greenCol, 1);
                Grid.SetColumn(blueCol, 2);
                stripedGrid.Children.Add(redCol);
                stripedGrid.Children.Add(greenCol);
                stripedGrid.Children.Add(blueCol);

                backgroundLayer.Visibility = Visibility.Visible;
                backgroundLayer.Children.Add(stripedGrid);
                var image = await RenderAndSampleAsync(presenter, 300, 300);
                var (allGreen, summary) = EvaluateSamples(image, IsStaticBgGreen);
                Record(allGreen, $"Case 7 (Oversized BackgroundLayer 900x300 in 300x300): {summary}");
                backgroundLayer.Children.Remove(stripedGrid);
                backgroundLayer.Visibility = Visibility.Collapsed;
                host.Children.Remove(presenter);
            }

            var allPassed = lines.Count == 7 && lines.All(line => line.StartsWith("PASS:", StringComparison.Ordinal));
            lines.Add(allPassed
                ? "PASS: All 7 static background centering checks passed."
                : "FAIL: One or more static background centering checks failed.");
            File.WriteAllLines(reportPath, lines);
        }
        catch (Exception exception)
        {
            lines.Add("FAIL: " + exception);
            File.WriteAllLines(reportPath, lines);
        }
        finally
        {
            try
            {
                if (Directory.Exists(blobDir))
                {
                    Directory.Delete(blobDir, recursive: true);
                }
            }
            catch
            {
            }

            Exit();
        }
    }

    private sealed class LocalStaticBgBlobStorage(string directory) : ISceneBlobStorageService
    {
        public Uri? GetBlobUri(Guid sceneId, string? blobId)
        {
            if (string.IsNullOrWhiteSpace(blobId))
            {
                return null;
            }

            var path = Path.Combine(directory, blobId);
            return File.Exists(path) ? new Uri($"ms-appdata:///local/StaticBgTest/{blobId}") : null;
        }

        public async Task<string> ImportAsync(Guid sceneId, Stream source, CancellationToken cancellationToken = default)
        {
            var id = $"{Guid.NewGuid():N}.png";
            await using var dest = File.Create(Path.Combine(directory, id));
            await source.CopyToAsync(dest, cancellationToken);
            return id;
        }
    }

    private static async Task<byte[]> CreateStripedPngBytesAsync(int width, int height, bool horizontal)
    {
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var band = horizontal
                    ? (x * 3) / width
                    : (y * 3) / height;
                byte r = band == 0 ? (byte)255 : (byte)0;
                byte g = band == 1 ? (byte)255 : (byte)0;
                byte b = band == 2 ? (byte)255 : (byte)0;
                var offset = (y * width + x) * 4;
                pixels[offset] = b;
                pixels[offset + 1] = g;
                pixels[offset + 2] = r;
                pixels[offset + 3] = 255;
            }
        }

        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)width, (uint)height, 96, 96, pixels);
        await encoder.FlushAsync();
        stream.Seek(0);
        await using var readStream = stream.AsStreamForRead();
        using var copy = new MemoryStream();
        await readStream.CopyToAsync(copy);
        return copy.ToArray();
    }

    private static async Task<BitmapImage> DecodeBitmapFromBytesAsync(byte[] pngBytes)
    {
        using var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(pngBytes.AsBuffer());
        stream.Seek(0);
        var bitmap = new BitmapImage();
        await bitmap.SetSourceAsync(stream);
        return bitmap;
    }

    private static async Task<(byte[] Pixels, int Width, int Height)> RenderAndSampleAsync(
        FrameworkElement target,
        int width,
        int height)
    {
        target.UpdateLayout();
        await WaitRenderFramesAsync(2);
        await WaitForPendingBitmapsAsync(target);
        target.UpdateLayout();
        await WaitRenderFramesAsync(2);

        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(target, width, height);
        var buffer = await bitmap.GetPixelsAsync();
        return (buffer.ToArray(), bitmap.PixelWidth, bitmap.PixelHeight);
    }

    private static async Task WaitRenderFramesAsync(int count)
    {
        for (var i = 0; i < count; i++)
        {
            var tcs = new TaskCompletionSource();
            void OnRendering(object? sender, object args)
            {
                CompositionTarget.Rendering -= OnRendering;
                tcs.TrySetResult();
            }

            CompositionTarget.Rendering += OnRendering;
            await tcs.Task;
        }
    }

    private static async Task WaitForPendingBitmapsAsync(DependencyObject root)
    {
        var pending = new List<BitmapImage>();
        foreach (var element in Descendants(root).Prepend(root))
        {
            BitmapImage? bitmap = element switch
            {
                Image { Source: BitmapImage img } when img.PixelWidth <= 0 => img,
                Border { Background: ImageBrush { ImageSource: BitmapImage img } } when img.PixelWidth <= 0 => img,
                Panel { Background: ImageBrush { ImageSource: BitmapImage img } } when img.PixelWidth <= 0 => img,
                Shape { Fill: ImageBrush { ImageSource: BitmapImage img } } when img.PixelWidth <= 0 => img,
                _ => null
            };
            if (bitmap != null)
            {
                pending.Add(bitmap);
            }
        }

        if (pending.Count == 0)
        {
            return;
        }

        var waiters = new List<Task>(pending.Count);
        var cleanups = new List<Action>(pending.Count);
        foreach (var bitmap in pending)
        {
            if (bitmap.PixelWidth > 0)
            {
                continue;
            }

            var tcs = new TaskCompletionSource();
            void OnOpened(object sender, RoutedEventArgs args) => tcs.TrySetResult();
            void OnFailed(object sender, ExceptionRoutedEventArgs args) => tcs.TrySetResult();
            bitmap.ImageOpened += OnOpened;
            bitmap.ImageFailed += OnFailed;
            cleanups.Add(() =>
            {
                bitmap.ImageOpened -= OnOpened;
                bitmap.ImageFailed -= OnFailed;
            });
            waiters.Add(tcs.Task);
        }

        try
        {
            if (waiters.Count > 0)
            {
                await Task.WhenAny(Task.WhenAll(waiters), Task.Delay(2000));
            }
        }
        finally
        {
            foreach (var cleanup in cleanups)
            {
                cleanup();
            }
        }
    }

    private static (bool AllMatch, string Summary) EvaluateSamples(
        (byte[] Pixels, int Width, int Height) image,
        Func<Color, bool> predicate)
    {
        if (image.Width <= 0 || image.Height <= 0 || image.Pixels.Length < image.Width * image.Height * 4)
        {
            return (false, $"empty buffer ({image.Width}x{image.Height})");
        }

        var points = new (string Label, int X, int Y)[]
        {
            ("L", Math.Clamp((int)(image.Width * 0.15), 0, image.Width - 1), Math.Clamp((int)(image.Height * 0.5), 0, image.Height - 1)),
            ("C", Math.Clamp((int)(image.Width * 0.5), 0, image.Width - 1), Math.Clamp((int)(image.Height * 0.5), 0, image.Height - 1)),
            ("R", Math.Clamp((int)(image.Width * 0.85), 0, image.Width - 1), Math.Clamp((int)(image.Height * 0.5), 0, image.Height - 1)),
            ("T", Math.Clamp((int)(image.Width * 0.5), 0, image.Width - 1), Math.Clamp((int)(image.Height * 0.15), 0, image.Height - 1)),
            ("B", Math.Clamp((int)(image.Width * 0.5), 0, image.Width - 1), Math.Clamp((int)(image.Height * 0.85), 0, image.Height - 1))
        };

        var allMatch = true;
        var parts = new List<string>(points.Length);
        foreach (var (label, x, y) in points)
        {
            var c = PixelAt(image, x, y);
            if (!predicate(c))
            {
                allMatch = false;
            }

            parts.Add($"{label}=({c.R},{c.G},{c.B},{c.A})");
        }

        return (allMatch, string.Join(" ", parts));
    }

    private static bool IsStaticBgGreen(Color c) => c.A > 235 && c.R < 20 && c.G > 235 && c.B < 20;

    private static bool IsStaticBgYellow(Color c) => c.A > 235 && c.R > 235 && c.G > 235 && c.B < 20;
}
