using LibVLCSharp.Platforms.Windows;
using LibVLCSharp.Shared;
using SharpDX;
using SharpDX.DXGI;
using Windows.Graphics.Display;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace OhMyLockScreen.Shared.Controls.Scene;

/// <summary>A video surface whose native resources belong to its presenter's lifetime.</summary>
internal sealed class BackgroundVideoView : Grid, IVideoView, IDisposable
{
    internal const int MaxSwapChainDimension = 4096;

    private readonly SwapChainPanel _panel = new();
    private VideoSwapChain? _swapChain;
    private DisplayInformation? _displayInformation;
    private (int Width, int Height, double ScaleX, double ScaleY)? _lastMetrics;
    private (int Width, int Height)? _fullFrameSize;
    private bool _holdingFrame;
    private bool _loaded;
    private bool _disposed;

    internal event EventHandler<InitializedEventArgs>? Initialized;
    internal event EventHandler? Releasing;
    internal event EventHandler<string>? Failed;

    public MediaPlayer? MediaPlayer { get; set; }

    internal BackgroundVideoView()
    {
        Children.Add(_panel);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        _panel.SizeChanged += OnSizeChanged;
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        _loaded = true;
        AttachDisplayInformation();
        UpdateSwapChain();
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        if (IsLoaded)
        {
            return;
        }

        _loaded = false;
        DetachDisplayInformation();
        ReleaseSwapChain();
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs args) => UpdateSwapChain();

    private void OnDpiChanged(DisplayInformation sender, object args) => UpdateSwapChain();

    private void AttachDisplayInformation()
    {
        if (_displayInformation != null)
        {
            return;
        }

        try
        {
            _displayInformation = DisplayInformation.GetForCurrentView();
            _displayInformation.DpiChanged += OnDpiChanged;
        }
        catch
        {
            _displayInformation = null;
        }
    }

    private void DetachDisplayInformation()
    {
        var display = _displayInformation;
        _displayInformation = null;
        if (display != null)
        {
            display.DpiChanged -= OnDpiChanged;
        }
    }

    private double GetDisplayScale()
    {
        var scale = _displayInformation?.RawPixelsPerViewPixel ?? 1.0;
        return double.IsFinite(scale) && scale > 0 ? scale : 1.0;
    }

    internal bool UseFullFrame(bool enabled)
    {
        if (enabled == _fullFrameSize.HasValue)
        {
            return enabled;
        }

        if (enabled)
        {
            if (MediaPlayer is not { VoutCount: > 0 } player || GetFrameSize(player) is not { } size)
            {
                return false;
            }

            _fullFrameSize = size;
        }
        else
        {
            _fullFrameSize = null;
        }

        UpdateSwapChain();
        return enabled;
    }

    internal static (int Width, int Height)? GetFrameSize(MediaPlayer player)
    {
        using var media = player.Media;
        if (media == null)
        {
            return null;
        }

        var selected = player.VideoTrack;
        var track = media.Tracks.FirstOrDefault(track =>
            track.TrackType == TrackType.Video && (selected < 0 || track.Id == selected));
        var video = track.Data.Video;
        if (video.Width == 0 || video.Height == 0)
        {
            return null;
        }

        var pixelAspect = video.SarNum > 0 && video.SarDen > 0 ? (double)video.SarNum / video.SarDen : 1;
        var width = video.Width * pixelAspect;
        var height = (double)video.Height;
        if (video.Orientation is VideoOrientation.LeftTop or VideoOrientation.LeftBottom
            or VideoOrientation.RightTop or VideoOrientation.RightBottom)
        {
            (width, height) = (height, width);
        }

        var metrics = ComputeSwapChainMetrics(width, height, 1, 1);
        return (metrics.Width, metrics.Height);
    }

    internal void HoldFrame(bool hold)
    {
        if (_holdingFrame != hold)
        {
            _holdingFrame = hold;
            UpdateSwapChain();
        }
    }

    private void UpdateSwapChain()
    {
        if (_disposed || !_loaded || _panel.ActualWidth <= 0 || _panel.ActualHeight <= 0)
        {
            return;
        }

        try
        {
            if (_swapChain != null && _holdingFrame)
            {
                _lastMetrics = null;
                _swapChain.FitFrame(_panel.ActualWidth, _panel.ActualHeight);
                return;
            }

            if (_swapChain != null && _fullFrameSize is { } frame)
            {
                // Keep pixels outside the current viewport so a held frame can be reframed without decoding again.
                _lastMetrics = null;
                _swapChain.UpdateFullFrame(frame.Width, frame.Height, _panel.ActualWidth, _panel.ActualHeight);
                return;
            }

            // Drive swapchain pixels from DIP size and display DPI so DWM scales zoomed stages uniformly with no async backbuffer jitter.
            var displayScale = GetDisplayScale();
            var metrics = ComputeSwapChainMetrics(
                _panel.ActualWidth,
                _panel.ActualHeight,
                displayScale,
                displayScale);
            if (_swapChain != null)
            {
                if (_lastMetrics == metrics)
                {
                    return;
                }

                _swapChain.UpdateSize(metrics.Width, metrics.Height, metrics.ScaleX, metrics.ScaleY);
                _lastMetrics = metrics;
                return;
            }

            _swapChain = new VideoSwapChain(metrics.Width, metrics.Height, metrics.ScaleX, metrics.ScaleY);
            _lastMetrics = metrics;
            using (var panel = ComObject.As<ISwapChainPanelNative>(_panel))
            {
                panel.SwapChain = _swapChain.SwapChain;
            }

            Initialized?.Invoke(this, new InitializedEventArgs(_swapChain.Options));
        }
        catch (Exception exception)
        {
            ReleaseSwapChain();
            Failed?.Invoke(this, $"无法初始化背景视频：{exception.Message}");
        }
    }

    internal static (int Width, int Height, double ScaleX, double ScaleY) ComputeSwapChainMetrics(
        double panelWidth,
        double panelHeight,
        double compositionScaleX,
        double compositionScaleY)
    {
        var safePanelWidth = double.IsFinite(panelWidth) && panelWidth > 0 ? panelWidth : 1;
        var safePanelHeight = double.IsFinite(panelHeight) && panelHeight > 0 ? panelHeight : 1;
        var safeScaleX = double.IsFinite(compositionScaleX) && compositionScaleX > 0 ? compositionScaleX : 1;
        var safeScaleY = double.IsFinite(compositionScaleY) && compositionScaleY > 0 ? compositionScaleY : 1;

        var rawWidth = safePanelWidth * safeScaleX;
        var rawHeight = safePanelHeight * safeScaleY;
        var maxRaw = Math.Max(rawWidth, rawHeight);
        int width;
        int height;
        if (maxRaw <= MaxSwapChainDimension)
        {
            width = Math.Max(1, (int)Math.Round(rawWidth));
            height = Math.Max(1, (int)Math.Round(rawHeight));
        }
        else
        {
            // Clamp oversized swapchains to stay well within D3D11 texture bounds.
            var clampFactor = MaxSwapChainDimension / maxRaw;
            width = Math.Clamp((int)Math.Round(rawWidth * clampFactor), 1, MaxSwapChainDimension);
            height = Math.Clamp((int)Math.Round(rawHeight * clampFactor), 1, MaxSwapChainDimension);
        }

        // Preserve exact panel DIP coverage even under fractional display scaling or 4096 clamping.
        return (width, height, width / safePanelWidth, height / safePanelHeight);
    }

    internal void Trim() => _swapChain?.Trim();

    private void ReleaseSwapChain()
    {
        var chain = _swapChain;
        _lastMetrics = null;
        _fullFrameSize = null;
        _holdingFrame = false;
        if (chain == null)
        {
            return;
        }

        _swapChain = null;
        try
        {
            // A child can unload before ScenePresenter; VLC must stop using these pointers first.
            Releasing?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            try
            {
                using var panel = ComObject.As<ISwapChainPanelNative>(_panel);
                panel.SwapChain = null;
            }
            finally
            {
                chain.Dispose();
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Loaded -= OnLoaded;
        Unloaded -= OnUnloaded;
        _panel.SizeChanged -= OnSizeChanged;
        DetachDisplayInformation();
        ReleaseSwapChain();
        MediaPlayer = null;
    }
}
