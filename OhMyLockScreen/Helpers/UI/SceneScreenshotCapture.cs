using System.Runtime.InteropServices.WindowsRuntime;
using CommunityToolkit.WinUI;
using Microsoft.Graphics.Canvas;
using OhMyLockScreen.Shared.Abstractions.Controls.Scene;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using OhMyLockScreen.Shared.Controls.Scene;
using OhMyLockScreen.Shared.Helpers;
using OhMyLockScreen.Shared.Models.Scene;
using Windows.Foundation;
using Windows.Graphics.DirectX;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Shapes;

namespace OhMyLockScreen.Helpers.UI;

/// <summary>按指定逻辑分辨率截取场景真实渲染画面并编码为 PNG，或保存为 16:9 场景预览图。</summary>
internal static class SceneScreenshotCapture
{
    internal const double DefaultLogicalWidth = 1920;
    internal const double DefaultLogicalHeight = 1080;
    internal const int PreviewOutputWidth = 1280;
    internal const int PreviewOutputHeight = 720;

    internal readonly record struct CapturedPngResult(byte[] PngBytes, int PixelWidth, int PixelHeight);

    internal static async Task<string> Capture16By9Async(
        SceneSettings scene,
        ScenePresenter livePresenter,
        Panel captureHost,
        ISceneBlobStorageService blobs,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(livePresenter);
        ArgumentNullException.ThrowIfNull(blobs);

        var captured = await Capture16By9PngAsync(scene, livePresenter, captureHost, blobs, cancellationToken);
        using var pngStream = new MemoryStream(captured.PngBytes, writable: false);
        return await blobs.ImportAsync(scene.SceneId, pngStream, cancellationToken);
    }

    internal static Task<CapturedPngResult> Capture16By9PngAsync(
        SceneSettings scene,
        ScenePresenter? livePresenter,
        Panel captureHost,
        ISceneBlobStorageService blobs,
        CancellationToken cancellationToken)
    {
        return CapturePngBytesAsync(
            scene,
            livePresenter,
            captureHost,
            (int)DefaultLogicalWidth,
            (int)DefaultLogicalHeight,
            PreviewOutputWidth,
            PreviewOutputHeight,
            cancellationToken,
            previewStorage: blobs);
    }

    internal static async Task<CapturedPngResult> CapturePngBytesAsync(
        SceneSettings scene,
        ScenePresenter? livePresenter,
        Panel captureHost,
        int logicalWidth,
        int logicalHeight,
        int outputWidth,
        int outputHeight,
        CancellationToken cancellationToken = default,
        ISceneBlobStorageService? previewStorage = null)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(captureHost);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(logicalWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(logicalHeight);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(outputWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(outputHeight);

        var snapshot = ConfigureFileHelper.CopyObject(scene);
        var videoPath = livePresenter == null && snapshot.Background.Mode == BackgroundMode.Video
            ? previewStorage?.GetBlobFilePath(snapshot.SceneId, snapshot.Background.BlobId)
            : null;
        using var videoFrame = videoPath != null
            ? await ScenePresenter.TryExtractMediaThumbnailAsync(videoPath, TimeSpan.Zero, cancellationToken)
            : snapshot.Background.Mode == BackgroundMode.Video && livePresenter?.Scene?.SceneId == scene.SceneId
                ? await livePresenter.TryCaptureVideoFrameAsync(cancellationToken)
                : null;
        cancellationToken.ThrowIfCancellationRequested();

        var capturePresenter = new ScenePresenter
        {
            Width = logicalWidth,
            Height = logicalHeight,
            IsEditing = false,
            SkipVideoPlayback = true,
            ShowSystemBackgroundPreview = snapshot.Background.Mode == BackgroundMode.None
                || (snapshot.Background.Mode == BackgroundMode.Video && videoFrame == null),
            IsHitTestVisible = false
        };

        if (livePresenter != null
            && (capturePresenter.ShowSystemBackgroundPreview
                || (snapshot.Background.Mode == BackgroundMode.Image && string.IsNullOrWhiteSpace(snapshot.Background.ImageBlobId))))
        {
            capturePresenter.SetPreloadedSystemWallpaper(livePresenter.CurrentSystemWallpaper);
        }

        capturePresenter.Scene = snapshot;
        Canvas.SetLeft(capturePresenter, 0);
        Canvas.SetTop(capturePresenter, 0);
        captureHost.Children.Add(capturePresenter);

        try
        {
            capturePresenter.UpdateLayout();
            await WaitRenderFramesAsync(2, cancellationToken);
            if (livePresenter == null)
            {
                await capturePresenter.SystemWallpaperReady.WaitAsync(cancellationToken);
            }

            var componentsReady = previewStorage != null
                ? WaitForComponentsAsync(capturePresenter.FindDescendants().OfType<IComponentLoadState>(), cancellationToken)
                : Task.CompletedTask;
            await Task.WhenAll(componentsReady, MaterializeAndWaitBitmapsAsync(capturePresenter, cancellationToken));
            capturePresenter.UpdateLayout();
            await WaitRenderFramesAsync(2, cancellationToken);

            var rtb = new RenderTargetBitmap();
            await rtb.RenderAsync(capturePresenter, outputWidth, outputHeight);
            if (rtb.PixelWidth <= 0 || rtb.PixelHeight <= 0)
            {
                throw new InvalidOperationException("场景渲染输出尺寸为空，无法生成预览图。");
            }

            var xamlBuffer = await rtb.GetPixelsAsync();
            var xamlBytes = xamlBuffer.ToArray();

            using var pngStream = new MemoryStream();
            if (videoFrame != null)
            {
                await EncodeVideoCompositePngAsync(
                    videoFrame,
                    xamlBytes,
                    rtb.PixelWidth,
                    rtb.PixelHeight,
                    outputWidth,
                    outputHeight,
                    pngStream);
                pngStream.Position = 0;
                return new CapturedPngResult(pngStream.ToArray(), outputWidth, outputHeight);
            }

            await EncodeXamlPngAsync(
                xamlBytes,
                rtb.PixelWidth,
                rtb.PixelHeight,
                outputWidth,
                outputHeight,
                pngStream);
            pngStream.Position = 0;
            return new CapturedPngResult(pngStream.ToArray(), outputWidth, outputHeight);
        }
        finally
        {
            captureHost.Children.Remove(capturePresenter);
        }
    }

    private static async Task EncodeVideoCompositePngAsync(
        SoftwareBitmap videoFrame,
        byte[] xamlBytes,
        int xamlWidth,
        int xamlHeight,
        int outputWidth,
        int outputHeight,
        Stream destination)
    {
        var device = CanvasDevice.GetSharedDevice();
        using var target = new CanvasRenderTarget(device, outputWidth, outputHeight, 96);
        using (var session = target.CreateDrawingSession())
        {
            session.Clear(Colors.Black);
            using var videoBitmap = CanvasBitmap.CreateFromSoftwareBitmap(device, videoFrame);
            DrawUniformToFill(session, videoBitmap, outputWidth, outputHeight);

            using var xamlBitmap = CanvasBitmap.CreateFromBytes(
                device,
                xamlBytes,
                xamlWidth,
                xamlHeight,
                DirectXPixelFormat.B8G8R8A8UIntNormalized);
            session.DrawImage(
                xamlBitmap,
                new Rect(0, 0, outputWidth, outputHeight),
                new Rect(0, 0, xamlWidth, xamlHeight));
        }

        using var raStream = new InMemoryRandomAccessStream();
        await target.SaveAsync(raStream, CanvasBitmapFileFormat.Png);
        raStream.Seek(0);
        await using var readStream = raStream.AsStreamForRead();
        await readStream.CopyToAsync(destination);
    }

    private static void DrawUniformToFill(
        CanvasDrawingSession session,
        CanvasBitmap bitmap,
        double targetWidth,
        double targetHeight)
    {
        var sourceWidth = bitmap.Size.Width;
        var sourceHeight = bitmap.Size.Height;
        if (sourceWidth <= 0 || sourceHeight <= 0)
        {
            return;
        }

        var scale = Math.Max(targetWidth / sourceWidth, targetHeight / sourceHeight);
        var cropWidth = targetWidth / scale;
        var cropHeight = targetHeight / scale;
        var cropX = (sourceWidth - cropWidth) / 2;
        var cropY = (sourceHeight - cropHeight) / 2;

        session.DrawImage(
            bitmap,
            new Rect(0, 0, targetWidth, targetHeight),
            new Rect(cropX, cropY, cropWidth, cropHeight));
    }

    private static async Task EncodeXamlPngAsync(
        byte[] xamlBytes,
        int width,
        int height,
        int outputWidth,
        int outputHeight,
        Stream destination)
    {
        using var raStream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, raStream);
        encoder.SetPixelData(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Premultiplied,
            (uint)width,
            (uint)height,
            96,
            96,
            xamlBytes);

        if (width != outputWidth || height != outputHeight)
        {
            encoder.BitmapTransform.ScaledWidth = (uint)outputWidth;
            encoder.BitmapTransform.ScaledHeight = (uint)outputHeight;
            encoder.BitmapTransform.InterpolationMode = BitmapInterpolationMode.Fant;
        }

        await encoder.FlushAsync();
        raStream.Seek(0);
        await using var readStream = raStream.AsStreamForRead();
        await readStream.CopyToAsync(destination);
    }

    internal static async Task WaitForComponentsAsync(
        IEnumerable<IComponentLoadState> components,
        CancellationToken cancellationToken)
    {
        var loads = components.Select(GetScreenshotDelayAsync).ToArray();
        if (loads.Length == 0)
        {
            return;
        }

        try
        {
            var delays = await Task.WhenAll(loads).WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
            var delay = delays.Max();
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, cancellationToken);
            }
        }
        catch (TimeoutException)
        {
            // 超时后按当前画面截图，避免阻塞后续场景。
        }
    }

    private static async Task<TimeSpan> GetScreenshotDelayAsync(IComponentLoadState component)
    {
        try
        {
            var delay = component.ScreenshotDelay;
            return await component.LoadCompletion ? delay : TimeSpan.Zero;
        }
        catch (Exception exception)
        {
            System.Diagnostics.Debug.WriteLine($"组件加载失败：{exception.Message}");
            return TimeSpan.Zero;
        }
    }

    private static async Task WaitRenderFramesAsync(int count, CancellationToken cancellationToken)
    {
        for (var index = 0; index < count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var tcs = new TaskCompletionSource();
            void OnRendering(object? sender, object args)
            {
                CompositionTarget.Rendering -= OnRendering;
                tcs.TrySetResult();
            }

            CompositionTarget.Rendering += OnRendering;
            try
            {
                using var registration = cancellationToken.Register(() =>
                {
                    CompositionTarget.Rendering -= OnRendering;
                    tcs.TrySetCanceled(cancellationToken);
                });
                await tcs.Task;
            }
            catch
            {
                CompositionTarget.Rendering -= OnRendering;
                throw;
            }
        }
    }

    private readonly record struct BitmapTarget(BitmapImage Bitmap, Uri Uri, Action<BitmapImage> Apply);

    private static async Task MaterializeAndWaitBitmapsAsync(DependencyObject root, CancellationToken cancellationToken)
    {
        var targets = CollectBitmapTargets(root).ToArray();
        if (targets.Length == 0)
        {
            return;
        }

        Dictionary<Uri, Task<BitmapImage?>>? localLoads = null;
        var fallbackBitmaps = new List<BitmapImage>();

        foreach (var target in targets)
        {
            if (IsLocalPackageUri(target.Uri))
            {
                localLoads ??= new Dictionary<Uri, Task<BitmapImage?>>();
                if (!localLoads.TryGetValue(target.Uri, out var loadTask))
                {
                    loadTask = TryLoadLocalBitmapAsync(target.Uri, cancellationToken);
                    localLoads[target.Uri] = loadTask;
                }
            }
            else
            {
                fallbackBitmaps.Add(target.Bitmap);
            }
        }

        if (localLoads != null)
        {
            var decodedByUri = new Dictionary<Uri, BitmapImage?>(localLoads.Count);
            foreach (var (uri, loadTask) in localLoads)
            {
                decodedByUri[uri] = await loadTask;
            }

            foreach (var target in targets)
            {
                if (!IsLocalPackageUri(target.Uri))
                {
                    continue;
                }

                if (decodedByUri.TryGetValue(target.Uri, out var decoded) && decoded != null)
                {
                    target.Apply(decoded);
                }
                else
                {
                    fallbackBitmaps.Add(target.Bitmap);
                }
            }
        }

        await WaitFallbackBitmapsAsync(fallbackBitmaps, cancellationToken);
    }

    private static bool IsLocalPackageUri(Uri uri) =>
        string.Equals(uri.Scheme, "ms-appdata", StringComparison.OrdinalIgnoreCase)
        || string.Equals(uri.Scheme, "ms-appx", StringComparison.OrdinalIgnoreCase);

    private static async Task<BitmapImage?> TryLoadLocalBitmapAsync(Uri uri, CancellationToken cancellationToken)
    {
        try
        {
            var file = await StorageFile.GetFileFromApplicationUriAsync(uri).AsTask(cancellationToken);
            using var stream = await file.OpenReadAsync().AsTask(cancellationToken);
            var decoded = new BitmapImage();
            await decoded.SetSourceAsync(stream).AsTask(cancellationToken);
            return decoded;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static async Task WaitFallbackBitmapsAsync(IReadOnlyList<BitmapImage> bitmaps, CancellationToken cancellationToken)
    {
        if (bitmaps.Count == 0)
        {
            return;
        }

        var waiters = new List<Task>(bitmaps.Count);
        var cleanups = new List<Action>(bitmaps.Count);
        foreach (var bitmap in bitmaps)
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

        if (waiters.Count == 0)
        {
            return;
        }

        try
        {
            await Task.WhenAny(
                Task.WhenAll(waiters),
                Task.Delay(TimeSpan.FromMilliseconds(1500), cancellationToken));
            cancellationToken.ThrowIfCancellationRequested();
        }
        finally
        {
            foreach (var cleanup in cleanups)
            {
                cleanup();
            }
        }
    }

    private static IEnumerable<BitmapTarget> CollectBitmapTargets(DependencyObject parent)
    {
        switch (parent)
        {
            case Image image when image.Source is BitmapImage { UriSource: { } uri }:
                yield return new BitmapTarget(
                    (BitmapImage)image.Source,
                    uri,
                    b => image.Source = b);
                break;
            case Border border:
                if (border.Background is ImageBrush bgBrush && bgBrush.ImageSource is BitmapImage { UriSource: { } bgUri })
                {
                    yield return new BitmapTarget(
                        (BitmapImage)bgBrush.ImageSource,
                        bgUri,
                        b => bgBrush.ImageSource = b);
                }

                if (border.BorderBrush is ImageBrush borderBrush && borderBrush.ImageSource is BitmapImage { UriSource: { } borderUri })
                {
                    yield return new BitmapTarget(
                        (BitmapImage)borderBrush.ImageSource,
                        borderUri,
                        b => borderBrush.ImageSource = b);
                }

                break;
            case Panel panel when panel.Background is ImageBrush panelBrush && panelBrush.ImageSource is BitmapImage { UriSource: { } panelUri }:
                yield return new BitmapTarget(
                    (BitmapImage)panelBrush.ImageSource,
                    panelUri,
                    b => panelBrush.ImageSource = b);
                break;
            case Shape shape:
                if (shape.Fill is ImageBrush fillBrush && fillBrush.ImageSource is BitmapImage { UriSource: { } fillUri })
                {
                    yield return new BitmapTarget(
                        (BitmapImage)fillBrush.ImageSource,
                        fillUri,
                        b => fillBrush.ImageSource = b);
                }

                if (shape.Stroke is ImageBrush strokeBrush && strokeBrush.ImageSource is BitmapImage { UriSource: { } strokeUri })
                {
                    yield return new BitmapTarget(
                        (BitmapImage)strokeBrush.ImageSource,
                        strokeUri,
                        b => strokeBrush.ImageSource = b);
                }

                break;
            case TextBlock textBlock when textBlock.Foreground is ImageBrush textBrush && textBrush.ImageSource is BitmapImage { UriSource: { } textUri }:
                yield return new BitmapTarget(
                    (BitmapImage)textBrush.ImageSource,
                    textUri,
                    b => textBrush.ImageSource = b);
                break;
            case Control control when control.Foreground is ImageBrush controlBrush && controlBrush.ImageSource is BitmapImage { UriSource: { } controlUri }:
                yield return new BitmapTarget(
                    (BitmapImage)controlBrush.ImageSource,
                    controlUri,
                    b => controlBrush.ImageSource = b);
                break;
        }

        var childrenCount = VisualTreeHelper.GetChildrenCount(parent);
        for (var index = 0; index < childrenCount; index++)
        {
            foreach (var nested in CollectBitmapTargets(VisualTreeHelper.GetChild(parent, index)))
            {
                yield return nested;
            }
        }
    }
}
