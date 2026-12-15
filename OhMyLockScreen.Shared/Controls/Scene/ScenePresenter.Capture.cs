using System.Diagnostics;
using OhMyLockScreen.VideoSurface;
using Windows.Graphics.Imaging;
using Windows.UI.Xaml.Media.Imaging;

namespace OhMyLockScreen.Shared.Controls.Scene;

public sealed partial class ScenePresenter
{
    internal async Task<SoftwareBitmap?> TryCaptureVideoFrameAsync(CancellationToken cancellationToken = default)
    {
        var path = _backgroundPath;
        if (path == null)
        {
            return null;
        }

        var position = BackgroundVideo.Position;
        try
        {
            var frame = await BackgroundVideo.CaptureFrameAsync(cancellationToken).ConfigureAwait(false);
            if (frame != null)
            {
                return frame;
            }
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            Debug.WriteLine($"截取视频帧失败：{error.Message}");
        }
        return await TryExtractMediaThumbnailAsync(path, position, cancellationToken).ConfigureAwait(false);
    }

    internal static async Task<SoftwareBitmap?> TryExtractMediaThumbnailAsync(
        string path, TimeSpan position, CancellationToken cancellationToken)
    {
        try
        {
            return await VideoFrameExtractor.ExtractAsync(path, position, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            Debug.WriteLine($"提取视频缩略图失败：{error.Message}");
            return null;
        }
    }

    internal async Task SetCaptureFrameAsync(SoftwareBitmap frame)
    {
        var source = new SoftwareBitmapSource();
        await source.SetBitmapAsync(frame);
        await ApplyBackgroundUpdateAsync(() => WallpaperImageBrush.ImageSource = source);
    }
}
