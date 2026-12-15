using System.Diagnostics;
using OhMyLockScreen.VideoSurface;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media.Imaging;

namespace OhMyLockScreen.Controls.Components;

public sealed partial class VideoComponent
{
    partial void StartStaticFrameCapture(string path, long request, ref bool handled)
    {
        handled = true;
        _ = CaptureStaticFrameCoreAsync(path, request);
    }

    private async Task CaptureStaticFrameCoreAsync(string path, long request)
    {
        try
        {
            using var frame = await VideoFrameExtractor.ExtractAsync(path, TimeSpan.Zero).ConfigureAwait(false);
            if (frame == null)
            {
                await ApplyRequestAsync(request, () => CompleteLoad(false)).ConfigureAwait(false);
                return;
            }

            var dispatcher = TryGetDispatcher();
            if (dispatcher == null)
            {
                return;
            }

            var applied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await dispatcher.RunAsync(CoreDispatcherPriority.Normal, async () =>
            {
                try
                {
                    if (!_loaded || request != _loadRequest)
                    {
                        return;
                    }

                    var source = new SoftwareBitmapSource();
                    await source.SetBitmapAsync(frame);
                    if (_loaded && request == _loadRequest)
                    {
                        StaticFrameImage.Source = source;
                        StaticFrameImage.Visibility = Visibility.Visible;
                        CompleteLoad(true);
                    }
                }
                catch (Exception exception)
                {
                    Debug.WriteLine($"无法应用视频静态帧：{exception.Message}");
                    CompleteLoad(false);
                }
                finally
                {
                    applied.TrySetResult();
                }
            });
            await applied.Task.ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"提取视频组件静态帧失败：{exception.Message}");
            await ApplyRequestAsync(request, () => CompleteLoad(false)).ConfigureAwait(false);
        }
    }
}
