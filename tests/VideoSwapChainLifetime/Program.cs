using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using OhMyLockScreen.VideoSurface;
using SharpDX;
using SharpDX.Direct3D11;
using Windows.UI.Xaml.Media;

static void Check(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException(message);
    }
}

static void CheckClock()
{
    var time = new ManualTime();
    var clock = new VideoPlaybackClock(time);
    clock.Play();
    time.Advance(1300);
    clock.Pause();
    time.Advance(300);
    Check(clock.Position.TotalMilliseconds == 1300, "Pause drifted.");
    clock.Seek(TimeSpan.FromSeconds(3));
    clock.Play();
    time.Advance(250);
    Check(clock.Position.TotalMilliseconds == 3250, "Resuming after seek jumped.");
    var first = new object();
    var second = new object();
    Check(clock.AcquireVoice("A", first) && !clock.AcquireVoice("a", second) &&
        clock.AcquireVoice("B", second), "Voice isolation failed.");
    clock.ReleaseVoice("A", second);
    Check(!clock.AcquireVoice("A", second), "Wrong voice owner.");
    clock.ReleaseVoice("A", first);
    Check(clock.AcquireVoice("A", second), "Voice transfer failed.");
    Check(VideoRenderer.Size(3840, 2160, 2) == (4096, 2304), "DPI clamp lost aspect.");
    Check(VideoSurface.IsDeviceLost(new SharpDXException(new Result(unchecked((int)0x887A0005)))), "DEVICE_REMOVED not classified.");
    Check(VideoSurface.IsDeviceLost(new SharpDXException(new Result(unchecked((int)0x887A0007)))), "DEVICE_RESET not classified.");
    Check(!VideoSurface.IsDeviceLost(new SharpDXException(Result.InvalidArg)), "Non-device-lost HRESULT misclassified.");
    Check(!VideoSurface.IsDeviceLost(new NotSupportedException()), "NotSupportedException misclassified.");
}

static void CheckQueue(string path)
{
    using var queue = new FrameQueue(path, 0, 0);
    long? cycle = null;
    for (int i = 0; i < 100; i++)
    {
        for (int j = 0; j < 15; j++)
        {
            long time = (long)i * 5000000 + (long)Math.Round(j * 10000000d / 30);
            Check(SpinWait.SpinUntil(() => queue.Count > 0, 5000), "Queue stalled.");
            var frame = queue.Take(time, cycle, out var boundary);
            Check(boundary == (i > 0 && j == 0), "Incorrect loop boundary.");
            if (boundary)
            {
                frame = queue.Take(time, null, out _);
            }

            using (frame)
            {
                Check(frame != null && frame.Time == time, $"Unexpected PTS {frame?.Time} at {time}.");
                cycle = frame!.CycleStart;
            }
        }
    }
    Check(queue.Dropped == 0, "Sequential playback dropped frames.");
    Check(SpinWait.SpinUntil(() => queue.Count == 3, 5000), "Missing prefetch.");
    queue.Seek(2000000);
    Check(SpinWait.SpinUntil(() => queue.Count == 3, 5000), "Seek stalled.");
    using var selected = queue.Take(2700000, null, out _);
    Check(selected?.Time == 2666667 && queue.Dropped == 2, "Did not select latest due frame.");
    queue.Pause(true);
    queue.Dispose();
    Check(queue.Completion.Wait(5000), "Cancellation did not interrupt backpressure.");
    Console.WriteLine("PASS 100 gapless loops, explicit seek, bounded prefetch and late-frame selection");
}

static void CheckDecodeCatchUp(string path)
{
    using var queue = new FrameQueue(path, 0, 0);
    Check(SpinWait.SpinUntil(() => queue.Count > 0, 5000), "Catch-up queue stalled at start.");
    long cycle;
    using (var first = queue.Take(0, null, out _))
    {
        Check(first != null && first.Time == 0, "Initial frame mismatch.");
        cycle = first!.CycleStart;
    }

    // 落后超过多帧但小于 SeekThreshold 时，解码线程应在像素转换前跳过过期帧而不是逐帧慢放。
    const long target = 10_000_000;
    int takes = 0;
    long reached = 0;
    while (takes < 5 && reached < target - 500_000)
    {
        Check(SpinWait.SpinUntil(() => queue.Count > 0, 5000), "Catch-up queue stalled.");
        using var frame = queue.Take(target, cycle, out _);
        if (frame != null)
        {
            reached = frame.Time;
            takes++;
        }
    }

    Check(reached >= target - 500_000 && queue.Dropped >= 50,
        $"Decoder did not catch up: reached={reached}, takes={takes}, dropped={queue.Dropped}.");
    queue.Dispose();
    Check(queue.Completion.Wait(5000), "Catch-up queue did not exit.");
    Console.WriteLine($"PASS decode-side catch-up (takes={takes}, dropped={queue.Dropped})");
}

static void CheckPixels(VideoRenderer renderer, bool transparent = true)
{
    using var surface = renderer.Chain.GetBackBuffer<Texture2D>(1);
    using var device = renderer.Chain.GetDevice<Device>();
    var description = surface.Description;
    description.Usage = ResourceUsage.Staging;
    description.CpuAccessFlags = CpuAccessFlags.Read;
    description.BindFlags = BindFlags.None;
    description.OptionFlags = ResourceOptionFlags.None;
    using var target = new Texture2D(device, description);
    var context = device.ImmediateContext;
    context.CopyResource(surface, target);
    var data = context.MapSubresource(target, 0, MapMode.Read, MapFlags.None);
    try
    {
        var pixels = new byte[96 * 4];
        Marshal.Copy(data.DataPointer + data.RowPitch * 32, pixels, 0, pixels.Length);
        if (transparent)
        {
            CheckAlpha(pixels);
        }
        else
        {
            Check(pixels[48 * 4 + 3] == 255, "Opaque video presented a transparent buffer.");
        }
    }
    finally
    {
        context.UnmapSubresource(target, 0);
    }
}

static void CheckAlpha(byte[] pixels)
{
    Check(pixels[16 * 4 + 3] == 0 && pixels[16 * 4 + 2] == 0 &&
        pixels[48 * 4 + 3] is >= 126 and <= 130 && pixels[48 * 4 + 2] is >= 120 and <= 130 &&
        pixels[80 * 4 + 3] >= 253, "Incorrect transparency or premultiplication.");
}

static void CheckConsecutivePresents(string path, bool transparent, bool software)
{
    using var renderer = new VideoRenderer(software);
    renderer.Resize(96, 64, 1);
    using var decoder = new MediaDecoder(path, renderer.DecoderDevice);
    using var converter = new PixelConverter();
    for (int cycle = 0; cycle < 2; cycle++)
    {
        int count = 0;
        while (decoder.Read(default))
        {
            using var frame = new VideoFrame(decoder, 0);
            frame.PrepareForUpload(converter);
            renderer.Draw(frame, Stretch.Fill);
            count++;
            try
            {
                CheckPixels(renderer, transparent);
            }
            catch (Exception error)
            {
                throw new InvalidOperationException($"{path}, cycle {cycle + 1}, frame {count}", error);
            }
        }
        Check(count > 2, "The test must exercise both flip buffers and reuse the first.");
        decoder.Seek(0);
    }
    Console.WriteLine($"PASS consecutive presents across loop: {Path.GetFileName(path)}, software={software}");
}

static void CheckVideo(string path, bool software)
{
    using var renderer = new VideoRenderer(software);
    renderer.Resize(96, 64, 1);
    using var decoder = new MediaDecoder(path, renderer.DecoderDevice);
    using var converter = new PixelConverter();
    int expected = 0;
    bool hardware = false;
    for (int cycle = 0; cycle < 2; cycle++)
    {
        int count = 0;
        while (decoder.Read(default))
        {
            if (++count != 1)
            {
                continue;
            }

            using var frame = new VideoFrame(decoder, 0);
            frame.PrepareForUpload(converter);
            hardware = frame.Hardware;
            renderer.Draw(frame, Stretch.Fill);
            using var bitmap = frame.Capture();
            if (Path.GetFileName(path) == "rotated.mp4")
            {
                Check(bitmap.PixelWidth == 96 && bitmap.PixelHeight == 213, "Rotation or pixel aspect lost.");
            }

            if (bitmap.PixelWidth == 96 && bitmap.PixelHeight == 64)
            {
                var buffer = new Windows.Storage.Streams.Buffer(96 * 64 * 4);
                bitmap.CopyToBuffer(buffer);
                CheckAlpha(buffer.ToArray());
                CheckPixels(renderer);
            }
            renderer.Resize(480, 640, 1.5);
            renderer.Draw(frame, Stretch.UniformToFill);
            renderer.Resize(96, 64, 1);
        }
        Check(count > 0 && (cycle == 0 || expected == count), $"Incomplete loop: {path} {count}/{expected}");
        expected = count;
        decoder.Seek(0);
    }
    if (Path.GetFileName(path) == "vp9-hw.webm")
    {
        Check(hardware, "Expected VP9+Alpha hardware decode for vp9-hw.webm.");
    }
    Console.WriteLine($"PASS {Path.GetFileName(path)} frames={expected} hardware={hardware}");
}

static void CheckHardwareVp9Alpha(string path)
{
    using var renderer = new VideoRenderer(false);
    renderer.Resize(96, 64, 1);
    var pointer = renderer.DecoderDevice;
    Check(pointer != 0, "Expected D3D11 hardware device.");
    using (var decoder = new MediaDecoder(path, pointer))
    using (var converter = new PixelConverter())
    {
        Check(decoder.Read(default), "Failed to read vp9-hw.webm.");
        using var frame = new VideoFrame(decoder, 0);
        frame.PrepareForUpload(converter);
        Check(frame.Hardware && frame.HardwareAlpha,
            $"Expected both color and alpha on D3D11VA (color={frame.Hardware}, alpha={frame.HardwareAlpha}).");
        renderer.Draw(frame, Stretch.Fill);
        CheckPixels(renderer, transparent: true);
        using var bitmap = frame.Capture();
        Check(bitmap.PixelWidth == 256 && bitmap.PixelHeight == 130, $"Unexpected capture size {bitmap.PixelWidth}x{bitmap.PixelHeight}.");
        var buffer = new Windows.Storage.Streams.Buffer(256 * 130 * 4);
        bitmap.CopyToBuffer(buffer);
        var pixels = buffer.ToArray();
        int row = 65 * 256 * 4;
        Check(pixels[row + 40 * 4 + 3] == 0 && pixels[row + 40 * 4 + 2] == 0 &&
            pixels[row + 128 * 4 + 3] is >= 124 and <= 132 && pixels[row + 128 * 4 + 2] is >= 118 and <= 132 &&
            pixels[row + 210 * 4 + 3] >= 253, "Incorrect hardware VP9+Alpha capture pixels.");
    }
    Console.WriteLine("PASS hardware VP9+Alpha render and capture");
}

static void CheckSoftwareFallbackMultithreaded(string path)
{
    using var renderer = new VideoRenderer(false);
    using var decoder = new MediaDecoder(path, renderer.DecoderDevice);
    Check(decoder.Read(default), $"Failed to decode fallback fixture {path}.");
    using var frame = new VideoFrame(decoder, 0);
    int expectedThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 6);
    Check(!frame.Hardware && !decoder.IsHardwareActive && decoder.ThreadCount == expectedThreads,
        $"Expected multithreaded software fallback (hw={frame.Hardware}, active={decoder.IsHardwareActive}, threads={decoder.ThreadCount}/{expectedThreads}).");
    Console.WriteLine($"PASS multithreaded software fallback: {Path.GetFileName(path)} threads={decoder.ThreadCount}");
}

static void CheckFrameQueueMissingFileError(string missingPath)
{
    using var renderer = new VideoRenderer(false);
    using var queue = new FrameQueue(missingPath, renderer.DecoderDevice, 0);
    Check(queue.Completion.Wait(5000), "Missing-file queue did not complete.");
    bool threwExpected = false;
    try
    {
        queue.Take(0, null, out _);
    }
    catch (InvalidDataException error) when (error.InnerException is FileNotFoundException)
    {
        threwExpected = true;
    }
    Check(threwExpected, "FrameQueue did not surface FileNotFoundException cleanly.");
    Console.WriteLine("PASS FrameQueue non-hardware error propagation");
}

static void Profile(string path)
{
    using var renderer = new VideoRenderer();
    renderer.Resize(3840, 2160, 1);
    using var decoder = new MediaDecoder(path, renderer.DecoderDevice);
    using var converter = new PixelConverter();
    var decode = new Stopwatch();
    var prepare = new Stopwatch();
    var draw = new Stopwatch();
    int frames = 0;
    bool hardware = false;
    bool hardwareAlpha = false;
    while (true)
    {
        decode.Start();
        bool success = decoder.Read(default);
        decode.Stop();
        if (!success)
        {
            break;
        }

        prepare.Start();
        using var frame = new VideoFrame(decoder, 0);
        hardware |= frame.Hardware;
        hardwareAlpha |= frame.HardwareAlpha;
        frame.PrepareForUpload(converter);
        prepare.Stop();
        draw.Start();
        renderer.Draw(frame, Stretch.UniformToFill);
        draw.Stop();
        frames++;
    }
    Console.WriteLine($"{frames} frames, duration {TimeSpan.FromTicks(decoder.End)}, hardware={hardware}, hardwareAlpha={hardwareAlpha}. Average ms/frame: " +
        $"decode={decode.Elapsed.TotalMilliseconds / frames:F2} prepare={prepare.Elapsed.TotalMilliseconds / frames:F2} " +
        $"draw={draw.Elapsed.TotalMilliseconds / frames:F2}");
}

if (args is ["--profile", var source])
{
    Profile(source);
    return;
}

CheckClock();
var folder = args.FirstOrDefault() ?? "artifacts/video-fixtures";
if (!File.Exists(Path.Combine(folder, "short.mp4")))
{
    throw new FileNotFoundException("Run tests/GenerateVideoFixtures.ps1 first.");
}

CheckConsecutivePresents(Path.Combine(folder, "short.mp4"), transparent: false, software: false);
CheckConsecutivePresents(Path.Combine(folder, "short.mp4"), transparent: false, software: true);
CheckConsecutivePresents(Path.Combine(folder, "vp9.webm"), transparent: true, software: true);
CheckConsecutivePresents(Path.Combine(folder, "vp9-hw.webm"), transparent: true, software: false);
CheckHardwareVp9Alpha(Path.Combine(folder, "vp9-hw.webm"));
CheckSoftwareFallbackMultithreaded(Path.Combine(folder, "vp9.webm"));
CheckFrameQueueMissingFileError(Path.Combine(folder, "missing-video.webm"));
CheckQueue(Path.Combine(folder, "short.mp4"));
CheckDecodeCatchUp(Path.Combine(folder, "fullhd.mp4"));
using (var vfr = new FrameQueue(Path.Combine(folder, "vfr.mp4"), 0, 4500000))
{
    Check(SpinWait.SpinUntil(() => vfr.Count == 3, 5000), "Variable-rate seek stalled.");
    using var due = vfr.Take(4500000, null, out _);
    using var future = vfr.Take(5000000, 0, out _);
    Check(due?.Time == 4000000 && future?.Time == 5000000, "Seek did not bracket variable-rate PTS.");
}
foreach (var path in Directory.GetFiles(folder))
{
    CheckVideo(path, false);
}

using (var offline = await VideoFrameExtractor.ExtractAsync(Path.Combine(folder, "rotated.mp4")))
{
    Check(offline.PixelWidth == 96 && offline.PixelHeight == 213, "Offline aspect mismatch.");
}

CheckVideo("tests/VideoBackgroundPreview/TestVideo.mp4", false);
CheckVideo(Path.Combine(folder, "short.mp4"), true);
for (int index = 0; index < 50; index++)
{
    var renderer = new VideoRenderer();
    renderer.Resize(800, 600, 1);
    var pointer = renderer.DecoderDevice;
    if (pointer != 0)
    {
        Marshal.AddRef(pointer);
    }

    var sample = index % 2 == 0 ? Path.Combine(folder, "short.mp4") : Path.Combine(folder, "vp9-hw.webm");
    var queue = new FrameQueue(sample, pointer, 0);
    Check(SpinWait.SpinUntil(() => queue.Count > 0, 5000), "Decoder failed to initialize.");
    using (var frame = queue.Take(0, null, out _))
    {
        renderer.Draw(frame!, Stretch.Uniform);
    }

    queue.Dispose();
    Check(queue.Completion.Wait(5000), "Decoder did not exit.");
    renderer.Dispose();
    renderer.Dispose();
    if (pointer != 0)
    {
        Check(Marshal.Release(pointer) == 0, $"D3D11 device retained after cycle {index}.");
    }
}
Console.WriteLine("PASS 50 decode/render/release cycles");

sealed class ManualTime : TimeProvider
{
    private long _time;
    public override long TimestampFrequency => 1000;
    public override long GetTimestamp() => _time;
    internal void Advance(long milliseconds) => _time += milliseconds;
}
