using System.Diagnostics;
using System.Runtime.InteropServices;
using Windows.Foundation.Metadata;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.System;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Hosting;
using WinRT;

namespace OhMyLockScreen.Services.Diagnostics;

/// <summary>
/// 基于 Windows.Graphics.Capture 视觉树捕获的无像素读取帧率采样器。
/// 仅提取帧合成时间戳送入 <see cref="FrameRateMetricsCalculator"/>，在锁屏安全桌面或系统不支持时静默降级。
/// </summary>
internal sealed partial class WgcFrameRateSampler : IDisposable
{
    private const uint D3dDriverTypeHardware = 1;
    private const uint D3dDriverTypeWarp = 5;
    private const uint D3d11CreateDeviceBgraSupport = 0x20;
    private const uint D3d11SdkVersion = 7;
    private const int MaxPendingRenderAttempts = 12;

    private static readonly Guid IidDxgiDevice = new("54EC77FA-1377-44E6-8C32-88FD5F44C84C");
    private static readonly Guid IidCompositionTargetStatics = new("2B1AF03D-1ED2-4B59-BD00-7594EE92832B");

    private readonly FrameRateMetricsCalculator _calculator;
    private readonly Lock _sync = new();

    private CoreDispatcher? _coreDispatcher;
    private DispatcherQueue? _dispatcherQueue;
    private FrameworkElement? _pendingSizeTarget;
    private UIElement? _pendingRenderTarget;
    private EventRegistrationToken _pendingRenderToken;
    private bool _hasPendingRenderToken;
    private int _pendingRenderAttempts;
    private GraphicsCaptureItem? _item;
    private Direct3D11CaptureFramePool? _framePool;
    private GraphicsCaptureSession? _session;
    private IDirect3DDevice? _device;
    private SizeInt32 _poolSize;
    private volatile bool _isUnavailable;
    private int _unavailableSignaled;
    private volatile bool _disposed;

    public WgcFrameRateSampler(FrameRateMetricsCalculator calculator)
    {
        _calculator = calculator;
    }

    /// <summary>当前视图环境下 WGC 是否不可用或已失效。</summary>
    public bool IsUnavailable => _isUnavailable;

    /// <summary>捕获会话在运行期失效时在捕获的 UI 线程上触发。</summary>
    public event EventHandler? Unavailable;

    /// <summary>尝试开始捕获指定 UI 元素的合成帧。须在目标所属 UI 线程调用。</summary>
    public bool TryStart(UIElement target)
    {
        if (_disposed)
        {
            return false;
        }

        try
        {
            if (!IsSupported())
            {
                _isUnavailable = true;
                return false;
            }

            _coreDispatcher = target.Dispatcher;
            _dispatcherQueue = DispatcherQueue.GetForCurrentThread();

            // 提前请求交接 Visual，确保 XAML 在下一次合成提交时同步其实际 Size。
            _ = ElementCompositionPreview.GetElementVisual(target);

            // 视觉树尚未完成首次布局时延后至 SizeChanged 再启动捕获，避免 0x0 捕获项异常。
            if (target is FrameworkElement element && (element.ActualWidth <= 0d || element.ActualHeight <= 0d))
            {
                AttachPendingSizeChanged(element);
                return true;
            }

            if (TryStartCaptureCore(target, allowDeferral: true))
            {
                return true;
            }

            _isUnavailable = true;
            return false;
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"WGC 帧率采样器启动失败，已静默降级: {exception}");
            StopCore();
            _isUnavailable = true;
            return false;
        }
    }

    /// <summary>立即停止捕获并释放全部原生与 WinRT 资源。</summary>
    public void Stop()
    {
        DetachPendingWaits();
        StopCore();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        DetachPendingWaits();
        StopCore();
    }

    private static bool IsSupported()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362))
        {
            return false;
        }

        try
        {
            if (!ApiInformation.IsMethodPresent("Windows.Graphics.Capture.GraphicsCaptureItem", "CreateFromVisual"))
            {
                return false;
            }
        }
        catch
        {
            return false;
        }

        try
        {
            // 未声明 uap6:graphicsCapture 的 UWP AppContainer 调用 IsSupported() 会抛 UnauthorizedAccessException，
            // 但针对应用自身视觉树的 CreateFromVisual 无需清单能力仍可正常工作；仅当明确返回 false 时判定不支持。
            return GraphicsCaptureSession.IsSupported();
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void AttachPendingSizeChanged(FrameworkElement element)
    {
        DetachPendingWaits();
        _pendingSizeTarget = element;
        element.SizeChanged += OnPendingTargetSizeChanged;
    }

    private void AttachPendingRender(UIElement target)
    {
        DetachPendingWaits();
        _pendingRenderTarget = target;
        _pendingRenderAttempts = 0;
        try
        {
            // CsWinRT 会合并 CompositionTarget.Rendering 的托管订阅到首个视图的 UI 线程；
            // 直接按当前 UI 线程调用原生 add_Rendering/remove_Rendering，避免多视图跨线程回调失败。
            _pendingRenderToken = SubscribeRendering(OnPendingTargetRendering);
            _hasPendingRenderToken = true;
        }
        catch
        {
            _pendingRenderTarget = null;
            throw;
        }
    }

    private void DetachPendingWaits()
    {
        if (_pendingSizeTarget is { } element)
        {
            _pendingSizeTarget = null;
            element.SizeChanged -= OnPendingTargetSizeChanged;
        }

        if (_hasPendingRenderToken)
        {
            var token = _pendingRenderToken;
            _pendingRenderToken = default;
            _hasPendingRenderToken = false;
            try
            {
                UnsubscribeRendering(token);
            }
            catch
            {
                // 忽略窗口卸载期间的原生事件解绑异常。
            }
        }

        _pendingRenderTarget = null;
        _pendingRenderAttempts = 0;
    }

    private static unsafe EventRegistrationToken SubscribeRendering(EventHandler<object> handler)
    {
        using var target = ActivationFactory.Get("Windows.UI.Xaml.Media.CompositionTarget", IidCompositionTargetStatics);
        using var callback = ABI.System.EventHandler<object>.CreateMarshaler(handler);
        var pointer = target.ThisPtr;
        var addRendering = (delegate* unmanaged[Stdcall]<nint, nint, EventRegistrationToken*, int>)(*(nint**)pointer)[6];
        EventRegistrationToken token;
        ExceptionHelpers.ThrowExceptionForHR(addRendering(pointer, callback.ThisPtr, &token));
        return token;
    }

    private static unsafe void UnsubscribeRendering(EventRegistrationToken token)
    {
        using var target = ActivationFactory.Get("Windows.UI.Xaml.Media.CompositionTarget", IidCompositionTargetStatics);
        var pointer = target.ThisPtr;
        var removeRendering = (delegate* unmanaged[Stdcall]<nint, EventRegistrationToken, int>)(*(nint**)pointer)[7];
        ExceptionHelpers.ThrowExceptionForHR(removeRendering(pointer, token));
    }

    private void OnPendingTargetSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (_disposed || sender is not FrameworkElement element)
        {
            return;
        }

        if (args.NewSize.Width <= 0d || args.NewSize.Height <= 0d)
        {
            return;
        }

        DetachPendingWaits();
        try
        {
            if (!TryStartCaptureCore(element, allowDeferral: true))
            {
                MarkUnavailableAndNotify(deferCleanup: false);
            }
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"WGC 帧率采样器延后启动失败，已静默降级: {exception}");
            MarkUnavailableAndNotify(deferCleanup: false);
        }
    }

    private void OnPendingTargetRendering(object? sender, object e)
    {
        if (_disposed || _pendingRenderTarget is not { } target)
        {
            DetachPendingWaits();
            return;
        }

        try
        {
            if (target is FrameworkElement element && (element.ActualWidth <= 0d || element.ActualHeight <= 0d))
            {
                AttachPendingSizeChanged(element);
                return;
            }

            var visual = ElementCompositionPreview.GetElementVisual(target);
            if (visual.Size.X <= 0f || visual.Size.Y <= 0f)
            {
                if (++_pendingRenderAttempts < MaxPendingRenderAttempts)
                {
                    return;
                }

                // 连续多个渲染帧仍未获得交接 Visual 尺寸时，退回等待 SizeChanged（非布局元素则放弃）。
                if (target is FrameworkElement fallbackElement)
                {
                    AttachPendingSizeChanged(fallbackElement);
                }
                else
                {
                    DetachPendingWaits();
                    MarkUnavailableAndNotify(deferCleanup: false);
                }

                return;
            }

            DetachPendingWaits();
            if (!TryStartCaptureCore(target, allowDeferral: false))
            {
                MarkUnavailableAndNotify(deferCleanup: false);
            }
        }
        catch (Exception exception)
        {
            DetachPendingWaits();
            Debug.WriteLine($"WGC 帧率采样器等待合成提交失败，已静默降级: {exception}");
            MarkUnavailableAndNotify(deferCleanup: false);
        }
    }

    private bool TryStartCaptureCore(UIElement target, bool allowDeferral)
    {
        if (_disposed)
        {
            return false;
        }

        GraphicsCaptureItem? item = null;
        IDirect3DDevice? device = null;
        Direct3D11CaptureFramePool? framePool = null;
        GraphicsCaptureSession? session = null;

        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(target);
            if ((visual.Size.X <= 0f || visual.Size.Y <= 0f) && allowDeferral)
            {
                // 首次调用 GetElementVisual 时 XAML 尚未提交交接 Visual 尺寸，等下一次合成提交即可获得真实尺寸。
                AttachPendingRender(target);
                return true;
            }

            item = GraphicsCaptureItem.CreateFromVisual(visual);
            if (item is null)
            {
                return false;
            }

            if ((item.Size.Width <= 0 || item.Size.Height <= 0) && allowDeferral)
            {
                AttachPendingRender(target);
                return true;
            }

            if (item.Size.Width <= 0 || item.Size.Height <= 0)
            {
                return false;
            }

            device = CreateDirect3DDevice();
            if (device is null)
            {
                return false;
            }

            // 帧池尺寸必须与 item.Size 匹配，否则 WGC 在送出首帧后会等待 Recreate 而停发后续帧。
            var poolSize = new SizeInt32
            {
                Width = Math.Max(1, item.Size.Width),
                Height = Math.Max(1, item.Size.Height)
            };

            framePool = Direct3D11CaptureFramePool.CreateFreeThreaded(
                device,
                DirectXPixelFormat.B8G8R8A8UIntNormalized,
                1,
                poolSize);

            session = framePool.CreateCaptureSession(item);
            TrySetMinUpdateInterval(session);
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)
                && ApiInformation.IsPropertyPresent("Windows.Graphics.Capture.GraphicsCaptureSession", "IsCursorCaptureEnabled"))
            {
                session.IsCursorCaptureEnabled = false;
            }

            lock (_sync)
            {
                if (_disposed)
                {
                    DisposeQuietly(session, framePool, device);
                    return false;
                }

                _item = item;
                _device = device;
                _framePool = framePool;
                _session = session;
                _poolSize = poolSize;
            }

            item.Closed += OnItemClosed;
            framePool.FrameArrived += OnFrameArrived;
            session.StartCapture();
            return true;
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"WGC 捕获会话初始化失败，已静默降级: {exception}");

            bool ownsLocals;
            lock (_sync)
            {
                ownsLocals = !ReferenceEquals(_session, session) && !ReferenceEquals(_framePool, framePool);
            }

            if (ownsLocals)
            {
                DisposeQuietly(session, framePool, device);
            }
            else
            {
                StopCore();
            }

            return false;
        }
    }

    private static void TrySetMinUpdateInterval(GraphicsCaptureSession session)
    {
        try
        {
            // 默认捕获间隔会漏掉高刷帧，设为零仍可能沿用系统默认值。
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100)
                && ApiInformation.IsPropertyPresent("Windows.Graphics.Capture.GraphicsCaptureSession", "MinUpdateInterval"))
            {
                session.MinUpdateInterval = TimeSpan.FromMilliseconds(1);
            }
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"WGC 无法调整捕获间隔，沿用系统默认值: {exception}");
        }
    }

    private void OnFrameArrived(Direct3D11CaptureFramePool sender, object args)
    {
        if (_disposed || _isUnavailable)
        {
            return;
        }

        try
        {
            SizeInt32 contentSize;
            using (var frame = sender.TryGetNextFrame())
            {
                if (frame is null || _disposed)
                {
                    return;
                }

                _calculator.RecordFrame(frame.SystemRelativeTime);
                contentSize = frame.ContentSize;
            }

            if (contentSize.Width > 0 && contentSize.Height > 0)
            {
                IDirect3DDevice? device = null;
                Direct3D11CaptureFramePool? framePool = null;
                lock (_sync)
                {
                    if (!_disposed
                        && ReferenceEquals(_framePool, sender)
                        && _device is not null
                        && (contentSize.Width != _poolSize.Width || contentSize.Height != _poolSize.Height))
                    {
                        _poolSize = contentSize;
                        device = _device;
                        framePool = _framePool;
                    }
                }

                if (device is not null && framePool is not null)
                {
                    framePool.Recreate(
                        device,
                        DirectXPixelFormat.B8G8R8A8UIntNormalized,
                        1,
                        contentSize);
                }
            }
        }
        catch (Exception exception)
        {
            if (_disposed)
            {
                return;
            }

            Debug.WriteLine($"WGC 帧到达回调异常，已静默停止: {exception}");
            MarkUnavailableAndNotify(deferCleanup: true);
        }
    }

    private void OnItemClosed(GraphicsCaptureItem sender, object args)
    {
        if (_disposed)
        {
            return;
        }

        MarkUnavailableAndNotify(deferCleanup: true);
    }

    private void MarkUnavailableAndNotify(bool deferCleanup)
    {
        if (Interlocked.Exchange(ref _unavailableSignaled, 1) != 0)
        {
            return;
        }

        _isUnavailable = true;
        if (!deferCleanup)
        {
            StopCore();
            DispatchUnavailable(stopBeforeNotify: false);
            return;
        }

        // 不在 WGC 回调栈内同步释放 FramePool/Session，避免重入死锁。
        if (!DispatchUnavailable(stopBeforeNotify: true))
        {
            ThreadPool.QueueUserWorkItem(static state => ((WgcFrameRateSampler)state!).StopCore(), this);
        }
    }

    private bool DispatchUnavailable(bool stopBeforeNotify)
    {
        if (_disposed)
        {
            return false;
        }

        try
        {
            if (_coreDispatcher is { } coreDispatcher)
            {
                if (!stopBeforeNotify && coreDispatcher.HasThreadAccess)
                {
                    Unavailable?.Invoke(this, EventArgs.Empty);
                }
                else
                {
                    _ = coreDispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                    {
                        if (stopBeforeNotify)
                        {
                            StopCore();
                        }

                        if (!_disposed)
                        {
                            Unavailable?.Invoke(this, EventArgs.Empty);
                        }
                    });
                }

                return true;
            }

            if (_dispatcherQueue is { } queue)
            {
                return queue.TryEnqueue(() =>
                {
                    if (stopBeforeNotify)
                    {
                        StopCore();
                    }

                    if (!_disposed)
                    {
                        Unavailable?.Invoke(this, EventArgs.Empty);
                    }
                });
            }
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"无法向 UI 线程通知 WGC 不可用状态: {exception}");
        }

        return false;
    }

    private void StopCore()
    {
        GraphicsCaptureItem? item;
        GraphicsCaptureSession? session;
        Direct3D11CaptureFramePool? framePool;
        IDirect3DDevice? device;

        lock (_sync)
        {
            item = _item;
            session = _session;
            framePool = _framePool;
            device = _device;

            _item = null;
            _session = null;
            _framePool = null;
            _device = null;
            _poolSize = default;
        }

        if (item is not null)
        {
            try
            {
                item.Closed -= OnItemClosed;
            }
            catch
            {
                // 忽略卸载期间的 WinRT 解绑异常。
            }
        }

        if (framePool is not null)
        {
            try
            {
                framePool.FrameArrived -= OnFrameArrived;
            }
            catch
            {
                // 忽略卸载期间的 WinRT 解绑异常。
            }
        }

        DisposeQuietly(session, framePool, device);
    }

    private static void DisposeQuietly(
        GraphicsCaptureSession? session,
        Direct3D11CaptureFramePool? framePool,
        IDirect3DDevice? device)
    {
        try
        {
            session?.Dispose();
        }
        catch
        {
        }

        try
        {
            framePool?.Dispose();
        }
        catch
        {
        }

        try
        {
            device?.Dispose();
        }
        catch
        {
        }
    }

    private static IDirect3DDevice? CreateDirect3DDevice()
    {
        nint d3dDevice = 0;
        nint dxgiDevice = 0;
        nint inspectableDevice = 0;

        try
        {
            int hr = D3D11CreateDevice(
                adapter: 0,
                driverType: D3dDriverTypeHardware,
                software: 0,
                flags: D3d11CreateDeviceBgraSupport,
                featureLevels: 0,
                featureLevelCount: 0,
                sdkVersion: D3d11SdkVersion,
                device: out d3dDevice,
                featureLevel: 0,
                immediateContext: 0);

            if (hr < 0 || d3dDevice == 0)
            {
                if (d3dDevice != 0)
                {
                    Marshal.Release(d3dDevice);
                    d3dDevice = 0;
                }

                hr = D3D11CreateDevice(
                    adapter: 0,
                    driverType: D3dDriverTypeWarp,
                    software: 0,
                    flags: D3d11CreateDeviceBgraSupport,
                    featureLevels: 0,
                    featureLevelCount: 0,
                    sdkVersion: D3d11SdkVersion,
                    device: out d3dDevice,
                    featureLevel: 0,
                    immediateContext: 0);

                if (hr < 0 || d3dDevice == 0)
                {
                    return null;
                }
            }

            hr = Marshal.QueryInterface(d3dDevice, in IidDxgiDevice, out dxgiDevice);
            if (hr < 0 || dxgiDevice == 0)
            {
                return null;
            }

            hr = CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice, out inspectableDevice);
            if (hr < 0 || inspectableDevice == 0)
            {
                return null;
            }

            // FromAbi 会增加一次引用计数，原 inspectableDevice 仍需在 finally 中释放。
            return MarshalInterface<IDirect3DDevice>.FromAbi(inspectableDevice);
        }
        finally
        {
            if (inspectableDevice != 0)
            {
                Marshal.Release(inspectableDevice);
            }

            if (dxgiDevice != 0)
            {
                Marshal.Release(dxgiDevice);
            }

            if (d3dDevice != 0)
            {
                Marshal.Release(d3dDevice);
            }
        }
    }

    [LibraryImport("d3d11.dll")]
    private static partial int D3D11CreateDevice(
        nint adapter,
        uint driverType,
        nint software,
        uint flags,
        nint featureLevels,
        uint featureLevelCount,
        uint sdkVersion,
        out nint device,
        nint featureLevel,
        nint immediateContext);

    [LibraryImport("d3d11.dll")]
    private static partial int CreateDirect3D11DeviceFromDXGIDevice(
        nint dxgiDevice,
        out nint graphicsDevice);
}
