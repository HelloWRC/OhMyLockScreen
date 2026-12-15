using Windows.Graphics.Imaging;

namespace OhMyLockScreen.VideoSurface;

public static class VideoFrameExtractor
{
    public static Task<SoftwareBitmap> ExtractAsync(string path, TimeSpan position = default,
        CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        using var decoder = new MediaDecoder(path);
        long target = Math.Max(0, position.Ticks);
        if (decoder.Duration > 0 && target >= decoder.Duration)
        {
            target = 0;
        }

        if (target > 0)
        {
            decoder.Seek(target);
        }

        VideoFrame? selected = null;
        try
        {
            while (decoder.Read(cancellationToken))
            {
                if (decoder.Timestamp > target && selected != null)
                {
                    break;
                }

                selected?.Dispose();
                selected = new VideoFrame(decoder, 0);
                if (decoder.Timestamp >= target)
                {
                    break;
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            return selected?.Capture() ?? throw new InvalidDataException("视频没有可用帧。");
        }
        finally
        {
            selected?.Dispose();
        }
    }, cancellationToken);
}
