using System.Numerics;
using Windows.Devices.Input;
using Windows.Foundation;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Input;

namespace OhMyLockScreen.Shared.Controls.Scene;

/// <summary>从路由鼠标事件采样并映射为场景归一化偏移量。</summary>
internal sealed class PointerParallaxOffsetSource : IParallaxOffsetSource
{
    private readonly UIElement _sceneRoot;
    private readonly PointerEventHandler _pointerMovedHandler;
    private UIElement? _inputSurface;
    private Point? _pointer;
    private double _viewportWidth;
    private double _viewportHeight;
    private Vector2 _offset;
    private bool _disposed;

    public PointerParallaxOffsetSource(UIElement sceneRoot)
    {
        ArgumentNullException.ThrowIfNull(sceneRoot);
        _sceneRoot = sceneRoot;
        _pointerMovedHandler = OnPointerChanged;
    }

    public Vector2 Offset => _offset;

    public event EventHandler? OffsetChanged;

    public bool Attach(UIElement? inputSurface)
    {
        if (_disposed || ReferenceEquals(inputSurface, _inputSurface))
        {
            return false;
        }

        DetachInputSurface();
        _pointer = null;
        _offset = Vector2.Zero;

        _inputSurface = inputSurface;
        if (inputSurface != null)
        {
            inputSurface.PointerEntered += OnPointerChanged;
            inputSurface.AddHandler(UIElement.PointerMovedEvent, _pointerMovedHandler, true);
        }

        return true;
    }

    public void SetViewportSize(double width, double height)
    {
        _viewportWidth = width;
        _viewportHeight = height;
        _offset = ComputeNormalizedOffset();
    }

    public void SamplePointer(PointerRoutedEventArgs args)
    {
        if (_disposed || args.Pointer.PointerDeviceType != PointerDeviceType.Mouse || _inputSurface == null)
        {
            return;
        }

        SamplePoint(args.GetCurrentPoint(_inputSurface).Position);
    }

    public void SamplePoint(Point position)
    {
        if (_disposed || _inputSurface == null)
        {
            return;
        }

        _pointer = position;
        _offset = ComputeNormalizedOffset();
        OffsetChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Reset()
    {
        _pointer = null;
        _offset = Vector2.Zero;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        DetachInputSurface();
        _pointer = null;
        _offset = Vector2.Zero;
    }

    private void OnPointerChanged(object sender, PointerRoutedEventArgs args)
    {
        SamplePointer(args);
    }

    private void DetachInputSurface()
    {
        if (_inputSurface == null)
        {
            return;
        }

        _inputSurface.PointerEntered -= OnPointerChanged;
        _inputSurface.RemoveHandler(UIElement.PointerMovedEvent, _pointerMovedHandler);
        _inputSurface = null;
    }

    private Vector2 ComputeNormalizedOffset()
    {
        if (_viewportWidth <= 0 || _viewportHeight <= 0 || _inputSurface == null || _pointer is not { } pointer)
        {
            return Vector2.Zero;
        }

        var pointerInScene = ReferenceEquals(_inputSurface, _sceneRoot)
            ? pointer
            : _inputSurface.TransformToVisual(_sceneRoot).TransformPoint(pointer);
        return ParallaxMotionMath.CalculateNormalizedPointerOffset(pointerInScene, _viewportWidth, _viewportHeight);
    }
}
