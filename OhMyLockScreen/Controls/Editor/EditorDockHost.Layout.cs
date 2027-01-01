using System.Diagnostics;
using OhMyLockScreen.Models.Editor;
using OhMyLockScreen.Shared.Attributes;
using OhMyLockScreen.VideoSurface;
using Windows.Foundation;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Input;
using static OhMyLockScreen.Models.Editor.EditorDockGeometry;

namespace OhMyLockScreen.Controls.Editor;

public sealed partial class EditorDockHost
{
    private const double OuterInset = RailWidth + Gutter;
    private readonly UISettings _uiSettings = new();
    private EditorDockGeometry _current;
    private EditorDockGeometry _start;
    private EditorDockGeometry _target;
    private RenderingSubscription? _layoutRendering;
    private long _animationStart;
    private Size _size;
    private sealed record ResizeGesture(Thumb Divider, uint PointerId, DockResizeAnchor Anchor, EditorDockLayout Preview);
    private ResizeGesture? _resizing;

    internal Thickness Insets { get; private set; }

    internal void ResizeTo(Size size)
    {
        if (_size == size) return;
        _size = size;
        if (_opened) ArrangePanels();
    }

    internal void Animate(double progress, double offset)
    {
        LeftTransform.X = LeftRailTransform.X = -offset * (1 - progress);
        RightTransform.X = RightRailTransform.X = offset * (1 - progress);
        BottomTransform.Y = offset * (1 - progress);
        LeftArea.Opacity = RightArea.Opacity = BottomArea.Opacity = progress;
        LeftRail.Opacity = RightRail.Opacity = progress;
        LeftResize.Opacity = RightResize.Opacity = BottomResize.Opacity = progress;
    }

    private void ArrangePanels(bool animate = false, EditorDockLayout? preview = null)
    {
        bool Showing(EditorDockPane pane) => pane.Item is { } item && IsDisplayed(item);

        BottomLeftRail.MaxHeight = BottomRightRail.MaxHeight = _size.Height / 2;
        var target = EditorDockGeometry.Measure(preview ?? _layout, _size.Width, _size.Height, _maximized != null,
            Showing(LeftTop), Showing(LeftBottom), Showing(RightTop), Showing(RightBottom),
            Showing(BottomLeft), Showing(BottomRight));

        foreach (var pane in _panes.Values)
        {
            var visible = Showing(pane);
            pane.IsHitTestVisible = visible;
            pane.Opacity = visible ? 1 : 0;
        }

        StopLayoutAnimation();
        _target = target;
        if (animate && IsLoaded && Visibility == Visibility.Visible && _uiSettings.AnimationsEnabled && _current != target)
        {
            _start = _current;
            PreserveContentSize(LeftTop, LeftBottom, _start.Left, target.Left);
            PreserveContentSize(RightTop, RightBottom, _start.Right, target.Right);
            PreserveContentSize(BottomLeft, BottomRight, _start.Bottom, target.Bottom);
            _animationStart = Stopwatch.GetTimestamp();
            _layoutRendering = new RenderingSubscription(OnLayoutFrame);
        }
        else
        {
            FinishLayout();
        }
    }

    private void PreserveContentSize(EditorDockPane first, EditorDockPane second, DockBand from, DockBand to)
    {
        var reveal = from.Size == 0 || to.Size == 0;
        var extent = reveal ? Math.Max(from.Size, to.Size) : 0;
        var horizontal = first == BottomLeft;
        var width = horizontal ? 0 : extent - 2 * Gutter;
        var height = horizontal ? extent - Gutter : 0;
        first.SetContentBounds(width, height);
        second.SetContentBounds(width, height);
    }

    private void OnLayoutFrame(object? sender, object args)
    {
        var t = Stopwatch.GetElapsedTime(_animationStart).TotalMilliseconds / 250;
        if (t >= 1 || !_uiSettings.AnimationsEnabled)
        {
            FinishLayout();
            return;
        }

        ApplyGeometry(_start.Interpolate(_target, 1 - Math.Pow(1 - t, 3)));
    }

    private void StopLayoutAnimation()
    {
        _layoutRendering?.Dispose();
        _layoutRendering = null;
        _animationStart = 0;
    }

    private void FinishLayout()
    {
        StopLayoutAnimation();
        ApplyGeometry(_target);
        foreach (var pane in _panes.Values)
        {
            pane.SetContentBounds(0, 0);
            if (pane.Item is { } item && !IsDisplayed(item))
            {
                pane.Detach();
            }
        }
    }

    private void ApplyGeometry(EditorDockGeometry geometry)
    {
        _current = geometry;
        LeftColumn.Width = new GridLength(geometry.Left.Size);
        RightColumn.Width = new GridLength(geometry.Right.Size);
        BottomRow.Height = new GridLength(geometry.Bottom.Size);
        LeftArea.Visibility = Visible(geometry.Left.Size > 0);
        RightArea.Visibility = Visible(geometry.Right.Size > 0);
        BottomArea.Visibility = Visible(geometry.Bottom.Size > 0);
        LeftResize.Visibility = Visible(_target.Left.Size > 0 && _maximized == null);
        RightResize.Visibility = Visible(_target.Right.Size > 0 && _maximized == null);
        BottomResize.Visibility = Visible(_target.Bottom.Size > 0 && _maximized == null);

        (LeftFirst.Height, LeftSecond.Height) = Split(LeftSplit, geometry.Left);
        (RightFirst.Height, RightSecond.Height) = Split(RightSplit, geometry.Right);
        (BottomFirst.Width, BottomSecond.Width) = Split(BottomSplit, geometry.Bottom);

        var insets = new Thickness(geometry.LeftInset, 0, geometry.RightInset, geometry.Bottom.Size);
        if (!Insets.Equals(insets))
        {
            Insets = insets;
            InsetsChanged?.Invoke();
        }
    }

    private (GridLength, GridLength) Split(Thumb divider, DockBand band)
    {
        divider.Visibility = Visible(band.Gap > 0);
        if (divider == BottomSplit) divider.Width = band.Gap;
        else divider.Height = band.Gap;
        return (new GridLength(band.FirstRatio, GridUnitType.Star),
            new GridLength(1 - band.FirstRatio, GridUnitType.Star));
    }

    private void InitializeDividers()
    {
        foreach (var divider in new[] { LeftResize, RightResize, BottomResize, LeftSplit, RightSplit, BottomSplit })
        {
            // Thumb 负责捕获指针。使用宿主坐标，避免把移动中的 Thumb 当作下一帧的坐标原点。
            divider.AddHandler(PointerPressedEvent, new PointerEventHandler(OnResizePressed), true);
            divider.AddHandler(PointerMovedEvent, new PointerEventHandler(OnResizeMoved), true);
            divider.AddHandler(PointerReleasedEvent, new PointerEventHandler(OnResizeReleased), true);
            divider.DragCompleted += OnResizeCompleted;
            divider.PointerEntered += OnDividerEnter;
            divider.PointerExited += OnDividerExit;
        }
    }

    private static void OnDividerEnter(object sender, PointerRoutedEventArgs args)
    {
        if (sender is Thumb thumb)
        {
            var cursor = double.IsNaN(thumb.Width) ? CoreCursorType.SizeNorthSouth : CoreCursorType.SizeWestEast;
            Window.Current.CoreWindow.PointerCursor = new CoreCursor(cursor, 0);
        }
    }

    private void OnDividerExit(object sender, PointerRoutedEventArgs args)
    {
        if (_resizing == null) Window.Current.CoreWindow.PointerCursor = new CoreCursor(CoreCursorType.Arrow, 0);
    }

    private double SplitLength(Thumb divider)
    {
        if (divider == LeftSplit) return LeftFirst.ActualHeight + LeftSecond.ActualHeight;
        if (divider == RightSplit) return RightFirst.ActualHeight + RightSecond.ActualHeight;
        return BottomFirst.ActualWidth + BottomSecond.ActualWidth;
    }

    private double Extent(Thumb divider)
    {
        if (divider == LeftResize) return _current.Left.Size - 2 * Gutter;
        if (divider == RightResize) return _current.Right.Size - 2 * Gutter;
        if (divider == BottomResize) return _current.Bottom.Size - Gutter;
        var band = divider == LeftSplit ? _current.Left : divider == RightSplit ? _current.Right : _current.Bottom;
        return SplitLength(divider) * band.FirstRatio;
    }

    private double PointerPosition(Thumb divider, PointerRoutedEventArgs args)
    {
        var position = args.GetCurrentPoint(this).Position;
        return double.IsNaN(divider.Width) ? position.Y : position.X;
    }

    private void OnResizePressed(object sender, PointerRoutedEventArgs args)
    {
        if (_resizing != null || !args.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (_animationStart != 0) FinishLayout();
        var divider = (Thumb)sender;
        var anchor = new DockResizeAnchor(PointerPosition(divider, args), Extent(divider),
            divider == RightResize || divider == BottomResize);
        _resizing = new ResizeGesture(divider, args.Pointer.PointerId, anchor, _layout.Snapshot());
    }

    private void OnResizeMoved(object sender, PointerRoutedEventArgs args)
    {
        if (_resizing is not { } drag || !ReferenceEquals(drag.Divider, sender) || drag.PointerId != args.Pointer.PointerId) return;
        var position = PointerPosition(drag.Divider, args);
        SetExtent(drag.Divider, drag.Anchor.At(position), drag.Preview);
        ArrangePanels(preview: drag.Preview);
    }

    private void OnResizeReleased(object sender, PointerRoutedEventArgs args)
    {
        if (_resizing is not { } drag || !ReferenceEquals(drag.Divider, sender) || drag.PointerId != args.Pointer.PointerId) return;
        _resizing = null;
        var position = PointerPosition(drag.Divider, args);
        if (position != drag.Anchor.PointerStart)
        {
            SetExtent(drag.Divider, drag.Anchor.At(position), _layout);
            Save();
        }
        ArrangePanels();
    }

    private void OnResizeCompleted(object sender, DragCompletedEventArgs args)
    {
        Window.Current.CoreWindow.PointerCursor = new CoreCursor(CoreCursorType.Arrow, 0);
        if (args.Canceled && ReferenceEquals(_resizing?.Divider, sender))
        {
            _resizing = null;
            ArrangePanels();
        }
    }

    private Thumb GetDivider(EditorDockGroup group, bool horizontal)
    {
        if (IsBottom(group)) return horizontal ? BottomSplit : BottomResize;
        if (IsLeft(group)) return horizontal ? LeftResize : LeftSplit;
        return horizontal ? RightResize : RightSplit;
    }

    internal bool CanResize(EditorDockItem item, bool horizontal) =>
        GetDivider(item.Group, horizontal).Visibility == Visibility.Visible;

    internal void ResizePanel(EditorDockItem item, bool horizontal, double delta)
    {
        var group = item.Group;
        var divider = GetDivider(group, horizontal);
        if (divider.Visibility != Visibility.Visible) return;
        if (horizontal == IsBottom(group) && group is (EditorDockGroup.LeftBottom or EditorDockGroup.RightBottom or EditorDockGroup.BottomRight))
        {
            delta = -delta;
        }

        SetExtent(divider, Extent(divider) + delta, _layout);
        ArrangePanels(animate: true);
        Save();
    }

    private void SetExtent(Thumb divider, double requested, EditorDockLayout layout)
    {
        if (divider == LeftResize || divider == RightResize)
        {
            var left = divider == LeftResize;
            var available = _size.Width - 2 * OuterInset - CanvasMinimum;
            var other = left ? _current.Right.Size : _current.Left.Size;
            available -= other;
            if (available < EditorDockLayout.MinimumWidth) return;
            var width = Math.Clamp(requested, EditorDockLayout.MinimumWidth, available);
            if (left) layout.LeftWidth = width;
            else layout.RightWidth = width;
            // 窄窗下另一侧可能已经被压缩，按显示宽度计算，避免重新分摊拖动距离。
            if (other > 0)
            {
                if (left) layout.RightWidth = other - 2 * Gutter;
                else layout.LeftWidth = other - 2 * Gutter;
            }
        }
        else if (divider == BottomResize)
        {
            var available = _size.Height - Gutter - CanvasMinimum;
            if (available < EditorDockLayout.MinimumHeight) return;
            layout.BottomHeight = Math.Clamp(requested, EditorDockLayout.MinimumHeight, available);
        }
        else
        {
            var horizontal = divider == BottomSplit;
            var available = SplitLength(divider);
            var minimum = horizontal ? EditorDockLayout.MinimumWidth : EditorDockLayout.MinimumHeight;
            if (available <= 2 * minimum) return;
            var ratio = DockBand.SplitRatio(requested, available, minimum);
            if (divider == LeftSplit) layout.LeftRatio = ratio;
            else if (divider == RightSplit) layout.RightRatio = ratio;
            else layout.BottomRatio = ratio;
        }
    }
}
