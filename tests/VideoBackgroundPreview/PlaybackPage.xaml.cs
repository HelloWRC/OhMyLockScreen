using System.Diagnostics;
using Windows.ApplicationModel.Core;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using OhMyLockScreen.VideoSurface;
using Windows.Storage;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using System.Runtime.InteropServices.WindowsRuntime;

namespace VideoBackgroundPreview;

public sealed partial class PlaybackPage : Page
{
    private Exception? _failure;
    private bool _missed;

    public PlaybackPage()
    {
        InitializeComponent();
        Loaded += Run;
        First.Failed += Failure;
        Second.Failed += Failure;
    }

    private void Failure(object? sender, Exception error) => _failure = error;

    private async Task WaitAsync(Func<bool> condition, int seconds = 15)
    {
        var timer = Stopwatch.StartNew();
        while (!condition())
        {
            if (_failure != null)
            {
                throw _failure;
            }

            if (timer.Elapsed.TotalSeconds > seconds)
            {
                throw new TimeoutException($"{Status.Text} {First.State} {First.Statistics}");
            }

            await Task.Delay(30);
        }
    }

    private void Report(string line)
    {
        Status.Text = line;
        App.Report(line);
    }

    private async Task MeasureAsync(string path, bool dual)
    {
        var clock = new VideoPlaybackClock();
        First.Clock = Second.Clock = clock;
        First.Source = path;
        if (dual)
        {
            Second.Source = path;
        }

        await WaitAsync(() => First.Statistics.PresentedFrames > 0 && (!dual || Second.Statistics.PresentedFrames > 0));
        First.Play();
        await Task.Delay(2000);
        Report($"Starting {(dual ? "dual 1080p60" : "4K60")} measurement");
        var start = First.Statistics;
        var other = Second.Statistics;
        using var process = Process.GetCurrentProcess();
        var cpu = process.TotalProcessorTime;
        double maxDelta = 0;
        for (int i = 0; i < 60; i++)
        {
            await Task.Delay(1000);
            if (_failure != null)
            {
                throw _failure;
            }

            if (dual)
            {
                maxDelta = Math.Max(maxDelta, Math.Abs((First.Statistics.ClockOffset - Second.Statistics.ClockOffset).TotalMilliseconds));
            }
        }
        var seconds = (process.TotalProcessorTime - cpu).TotalSeconds;
        long local = 0, shared = 0;
        using var factory = new SharpDX.DXGI.Factory1();
        for (int index = 0; index < factory.GetAdapterCount1(); index++)
        {
            using var adapter = factory.GetAdapter1(index);
            using var memory = adapter.QueryInterface<SharpDX.DXGI.Adapter3>();
            local += memory.QueryVideoMemoryInfo(0, SharpDX.DXGI.MemorySegmentGroup.Local).CurrentUsage;
            shared += memory.QueryVideoMemoryInfo(0, SharpDX.DXGI.MemorySegmentGroup.NonLocal).CurrentUsage;
        }
        Report($"CPU seconds={seconds:F2} GPU local={local} shared={shared} max sampled delta={maxDelta:F2}ms");
        ReportStats(First.Statistics, start);
        if (dual)
        {
            ReportStats(Second.Statistics, other);
        }

        First.Close();
        Second.Close();
    }

    private void ReportStats(VideoPlaybackStatistics end, VideoPlaybackStatistics start)
    {
        long shown = end.PresentedFrames - start.PresentedFrames;
        long dropped = end.DroppedFrames - start.DroppedFrames;
        double rate = (double)dropped / Math.Max(1, shown + dropped);
        Report($"HW={end.HardwareAccelerated} shown={shown} dropped={dropped} loss={rate:P2} depth={end.QueueDepth}");
        if (shown < 3500 || rate >= 0.01 || !end.HardwareAccelerated)
        {
            _missed = true;
        }
    }

    private async Task CheckAudioAsync(string folder)
    {
        var clock = new VideoPlaybackClock();
        First.Clock = Second.Clock = clock;
        First.IsMuted = Second.IsMuted = false;
        First.Source = Second.Source = Path.Combine(folder, "silent.mp4");
        First.Play();
        await WaitAsync(() => First.Audio != null || Second.Audio != null);
        var owner = First.Audio != null ? First : Second;
        var other = owner == First ? Second : First;
        var audio = owner.Audio!;
        await Task.Delay(1800);
        Report($"Audio submitted={audio.Submitted} offset={audio.Offset.TotalMilliseconds:F2}ms error={audio.Failure}");
        if (other.Audio != null || audio.Submitted < 48000 || Math.Abs(audio.Offset.TotalMilliseconds) > 50)
        {
            throw new InvalidOperationException("Audio synchronization or deduplication failed.");
        }

        owner.IsMuted = true;
        await WaitAsync(() => other.Audio?.Submitted > 4800);
        owner.Source = Path.Combine(folder, "silent.mkv");
        owner.IsMuted = false;
        var submitted = other.Audio!.Submitted;
        await WaitAsync(() => owner.Audio?.Submitted > 4800 && other.Audio?.Submitted > submitted + 4800);
        First.IsMuted = Second.IsMuted = true;
        First.Close();
        Second.Close();
        Report("Audio ownership transferred and independent sources submitted concurrently");
    }

    private async Task CheckPngAsync(string folder)
    {
        using var bitmap = await VideoFrameExtractor.ExtractAsync(Path.Combine(folder, "vp9.webm"));
        var image = new SoftwareBitmapSource();
        await image.SetBitmapAsync(bitmap);
        CaptureBrush.ImageSource = image;
        CaptureLayer.UpdateLayout();
        for (int i = 0; i < 2; i++)
        {
            var tick = new TaskCompletionSource();
            void Frame(object? sender, object e)
            {
                Windows.UI.Xaml.Media.CompositionTarget.Rendering -= Frame;
                tick.TrySetResult();
            }
            Windows.UI.Xaml.Media.CompositionTarget.Rendering += Frame;
            await tick.Task;
        }
        var target = new RenderTargetBitmap();
        await target.RenderAsync(CaptureLayer, 96, 64);
        var pixels = (await target.GetPixelsAsync()).ToArray();
        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            (uint)target.PixelWidth, (uint)target.PixelHeight, 96, 96, pixels);
        encoder.BitmapTransform.ScaledWidth = 96;
        encoder.BitmapTransform.ScaledHeight = 64;
        encoder.BitmapTransform.InterpolationMode = BitmapInterpolationMode.Fant;
        await encoder.FlushAsync();
        stream.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(stream);
        var png = (await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            new BitmapTransform(), ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage))
            .DetachPixelData();
        int row = 32 * 96 * 4;
        Report($"PNG {target.PixelWidth}x{target.PixelHeight} B={png[row + 4 * 4]} alpha={png[row + 16 * 4 + 3]},{png[row + 48 * 4 + 3]},{png[row + 80 * 4 + 3]}");
        if (png[row + 4 * 4] < 250 || png[row + 16 * 4 + 3] != 0 || png[row + 48 * 4 + 3] is < 124 or > 132 ||
            png[row + 80 * 4 + 3] < 250)
        {
            throw new InvalidDataException("Transparent PNG or overlay order is incorrect.");
        }

        CaptureBrush.ImageSource = null;
        CaptureLayer.Visibility = Visibility.Collapsed;
        Report("Transparent XAML + video PNG verified");
    }

    private async Task CheckAcrossViewsAsync(string folder)
    {
        var clock = new VideoPlaybackClock();
        First.Clock = clock;
        First.Source = Path.Combine(folder, "fullhd.mp4");
        First.Play();
        await WaitAsync(() => First.Statistics.PresentedFrames >= 10);
        var view = CoreApplication.CreateNewView();
        var dispatcher = view.Dispatcher;
        var opened = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var resumed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int id = 0;
        PlaybackPage? page = null;
        await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
        {
            page = new PlaybackPage();
            page.Loaded -= page.Run;
            page.First.Opened += (_, _) => opened.TrySetResult(dispatcher.HasThreadAccess);
            page.First.Failed += (_, error) => opened.TrySetException(error);
            page.First.Clock = clock;
            page.First.Source = Path.Combine(folder, "vp9.webm");
            Window.Current.Content = page;
            id = ApplicationView.GetForCurrentView().Id;
            Window.Current.Activate();
        });
        try
        {
            if (!await ApplicationViewSwitcher.TryShowAsStandaloneAsync(id))
            {
                throw new InvalidOperationException("Cannot show second view.");
            }

            if (!await opened.Task.WaitAsync(TimeSpan.FromSeconds(10)))
            {
                throw new InvalidOperationException("Second view opened on another view's UI thread.");
            }

            await Task.Delay(1800);
            First.Pause();
            await Task.Delay(150);
            VideoPlaybackStatistics other = default;
            await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => other = page!.First.Statistics);
            var delta = (First.Statistics.ClockOffset - other.ClockOffset).Duration();
            Report($"Cross-window pause delta={delta.TotalMilliseconds:F2}ms frames={other.PresentedFrames}");
            if (other.PresentedFrames < 10 || delta.TotalMilliseconds > 50)
            {
                throw new InvalidOperationException("Cross-window synchronization failed.");
            }

            First.Close();
            await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                page!.First.LoopBoundary += (_, _) => resumed.TrySetResult(dispatcher.HasThreadAccess);
            });
            clock.Play();
            if (!await resumed.Task.WaitAsync(TimeSpan.FromSeconds(10)))
            {
                throw new InvalidOperationException("Remaining view resumed on another view's UI thread.");
            }
            Report("Cross-window rendering stayed on the owning UI thread after close and resume");
        }
        finally
        {
            await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                page!.First.Close();
                Window.Current.Close();
            });
            First.Close();
        }
    }

    private async void Run(object sender, RoutedEventArgs args)
    {
        Loaded -= Run;
        try
        {
            var sample = await StorageFile.GetFileFromApplicationUriAsync(new Uri("ms-appx:///TestVideo.mp4"));
            var blob = await sample.CopyAsync(ApplicationData.Current.LocalFolder, new string('a', 64),
                NameCollisionOption.ReplaceExisting);
            Report("Opening 4K60");
            First.Source = blob.Path;
            First.Play();
            await WaitAsync(() => First.Statistics.PresentedFrames >= 10);
            Report($"4K {First.Statistics}");
            First.Pause();
            var before = First.Position;
            await Task.Delay(200);
            using var frame = await First.CaptureFrameAsync();
            if (frame?.PixelWidth != 3840 || First.Position != before)
            {
                throw new InvalidDataException("Pause/capture");
            }

            await First.SeekAsync(TimeSpan.FromSeconds(2)).WaitAsync(TimeSpan.FromSeconds(5));
            First.IsLooping = false;
            First.Play();
            await WaitAsync(() => First.State == VideoPlaybackState.Ended);
            Report($"Held {First.Statistics}");
            First.Close();
            var folder = Path.Combine(Windows.ApplicationModel.Package.Current.InstalledLocation.Path, "Fixtures");
            if (Directory.Exists(folder))
            {
                await CheckPngAsync(folder);
                var clock = new VideoPlaybackClock();
                First.Clock = Second.Clock = clock;
                First.IsLooping = true;
                First.Source = Path.Combine(folder, "vp9.webm");
                Second.Source = Path.Combine(folder, "short.mp4");
                await WaitAsync(() => First.Statistics.PresentedFrames > 0 && Second.Statistics.PresentedFrames > 0);
                First.Play();
                await WaitAsync(() => clock.Position.TotalSeconds >= 2);
                Second.Pause();
                Report($"Synchronized {First.Statistics} / {Second.Statistics}");
                if (First.Statistics.PresentedFrames < 30 || Second.Statistics.PresentedFrames < 30)
                {
                    throw new InvalidDataException("Loop playback stalled");
                }
            }
            Second.Close();
            First.Close();
            if (Directory.Exists(folder))
            {
                await CheckAudioAsync(folder);
                await CheckAcrossViewsAsync(folder);
            }
            await MeasureAsync(blob.Path, false);
            if (Directory.Exists(folder))
            {
                await MeasureAsync(Path.Combine(folder, "fullhd.mp4"), true);
            }

            Report(_missed ? "FAIL: Performance threshold missed" : "PASS");
        }
        catch (Exception error) { Report($"FAIL: {error}"); }
        finally
        {
            First.Close();
            Second.Close();
        }
    }
}
