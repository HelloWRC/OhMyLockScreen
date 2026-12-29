using OhMyLockScreen.Models.Editor;
using OhMyLockScreen.Shared.Attributes;
using Windows.Foundation;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using static OhMyLockScreen.Models.Editor.EditorDockGeometry;

namespace OhMyLockScreen.Controls.Editor;

public sealed partial class EditorDockHost
{
    private EditorDockItem? _pressedItem;
    private EditorDockItem? _dragItem;
    private uint? _pointerId;
    private Point _origin;

    private readonly record struct DropPosition(EditorDockGroup Group, int Index, Rect Preview);

    private void InitializeDragging()
    {
        // 侧栏按钮自行捕获指针并处理路由事件，标题空白处由宿主捕获。
        AddHandler(PointerPressedEvent, new PointerEventHandler(OnIconPressed), true);
        AddHandler(PointerMovedEvent, new PointerEventHandler(OnPanelMoved), true);
        AddHandler(PointerReleasedEvent, new PointerEventHandler(OnPanelReleased), true);
        AddHandler(PointerCanceledEvent, new PointerEventHandler(OnPanelCanceled), true);
        AddHandler(PointerCaptureLostEvent, new PointerEventHandler(OnCaptureLost), true);
        Unloaded += (_, _) =>
        {
            EndDrag();
            _pointerPending = false;
            _pointerTarget = null;
        };
    }

    private void OnIconPressed(object sender, PointerRoutedEventArgs args)
    {
        if (Ancestor<Button>(args.OriginalSource as DependencyObject)?.DataContext is EditorDockButton button)
        {
            ArmDrag(button.Item, args);
        }
    }

    internal void BeginTitleDrag(EditorDockItem item, PointerRoutedEventArgs args)
    {
        if (ArmDrag(item, args))
        {
            CapturePointer(args.Pointer);
        }
    }

    private bool ArmDrag(EditorDockItem item, PointerRoutedEventArgs args)
    {
        var point = args.GetCurrentPoint(this);
        if (!point.Properties.IsLeftButtonPressed || _pointerId != null) return false;
        _pressedItem = item;
        _pointerId = point.PointerId;
        _origin = point.Position;
        return true;
    }

    private void OnPanelMoved(object sender, PointerRoutedEventArgs args)
    {
        if (_pointerId != args.Pointer.PointerId || _pressedItem == null) return;
        var point = args.GetCurrentPoint(this).Position;
        if (_dragItem == null)
        {
            if (Math.Abs(point.X - _origin.X) < 5 && Math.Abs(point.Y - _origin.Y) < 5) return;
            _dragItem = _pressedItem;
            _pointerPending = false;
            DropSurface.Visibility = Visibility.Visible;
        }

        args.Handled = true;
        var position = GetDropPosition(point);
        DropPreview.Visibility = Visible(position.HasValue);
        if (position is { Preview: var bounds })
        {
            DropPreview.Margin = new Thickness(bounds.X, bounds.Y, 0, 0);
            DropPreview.Width = bounds.Width;
            DropPreview.Height = bounds.Height;
        }
    }

    private void OnPanelCanceled(object sender, PointerRoutedEventArgs args)
    {
        if (args.Pointer.PointerId == _pointerId) EndDrag();
    }

    private void OnCaptureLost(object sender, PointerRoutedEventArgs args)
    {
        if (args.Pointer.IsInContact) OnPanelCanceled(sender, args);
    }

    private void OnPanelReleased(object sender, PointerRoutedEventArgs args)
    {
        if (_pointerId != args.Pointer.PointerId) return;
        var item = _dragItem;
        var position = item == null ? null : GetDropPosition(args.GetCurrentPoint(this).Position);
        EndDrag();
        if (item == null) return;
        args.Handled = true;
        if (position is { } target)
        {
            Move(item, target.Group, target.Index);
        }
    }

    internal void EndDrag()
    {
        _pressedItem = _dragItem = null;
        _pointerId = null;
        DropSurface.Visibility = Visibility.Collapsed;
    }

    private DropPosition? GetDropPosition(Point point)
    {
        if (point.X < 0 || point.Y < 0 || point.X >= ActualWidth || point.Y >= ActualHeight) return null;
        var inner = Math.Max(0, ActualWidth - OuterInset * 2);
        var height = ActualHeight;
        var mid = ActualWidth / 2;
        if (point.X < RailWidth || point.X > ActualWidth - RailWidth)
        {
            return GetRailPosition(point);
        }

        var bottom = Insets.Bottom > 0 ? Insets.Bottom : Math.Min(height / 2, 64);
        if (point.Y >= height - bottom)
        {
            var split = BottomSplit.Visibility == Visibility.Visible ? BottomFirst.ActualWidth : inner / 2;
            var first = point.X < OuterInset + split;
            var extent = Insets.Bottom > 0 ? BottomRow.ActualHeight : Math.Min(height / 2, _layout.BottomHeight + Gutter);
            return new(first ? EditorDockGroup.BottomLeft : EditorDockGroup.BottomRight, -1,
                new Rect(first ? OuterInset : OuterInset + split, height - extent,
                    first ? split : Math.Max(0, inner - split), extent));
        }

        var left = point.X < Math.Max(Insets.Left, Math.Min(mid, ActualWidth - Insets.Right));
        var side = left ? Insets.Left : Insets.Right;
        var x = left ? point.X : ActualWidth - point.X;
        if (x > Math.Max(side, RailWidth + 64)) return null;

        var currentWidth = left ? LeftColumn.ActualWidth : RightColumn.ActualWidth;
        var width = currentWidth > 0 ? Math.Max(0, currentWidth - 2 * Gutter)
            : Math.Min(inner / 2, left ? _layout.LeftWidth : _layout.RightWidth);
        var area = Math.Max(0, height - Insets.Bottom);
        var divider = left ? LeftSplit : RightSplit;
        var splitY = divider.Visibility == Visibility.Visible
            ? (left ? LeftFirst : RightFirst).ActualHeight : area / 2;
        var top = point.Y < splitY;
        var group = left
            ? top ? EditorDockGroup.LeftTop : EditorDockGroup.LeftBottom
            : top ? EditorDockGroup.RightTop : EditorDockGroup.RightBottom;
        return new(group, -1, new Rect(left ? OuterInset : ActualWidth - OuterInset - width,
            top ? 0 : splitY, width, top ? splitY : Math.Max(0, area - splitY)));
    }

    private DropPosition GetRailPosition(Point point)
    {
        var left = point.X < RailWidth;
        var root = left ? LeftRail : RightRail;
        var group = left
            ? point.Y < ActualHeight / 2 ? EditorDockGroup.LeftTop : EditorDockGroup.LeftBottom
            : point.Y < ActualHeight / 2 ? EditorDockGroup.RightTop : EditorDockGroup.RightBottom;
        var y = point.Y;
        var index = -1;
        foreach (var hit in VisualTreeHelper.FindElementsInHostCoordinates(
            TransformToVisual(null).TransformPoint(point), root, true))
        {
            if (hit is not Button { DataContext: EditorDockButton button } icon) continue;

            group = button.Item.Group;
            var start = icon.TransformToVisual(this).TransformPoint(default).Y;
            var after = point.Y > start + icon.ActualHeight / 2;
            y = after ? start + icon.ActualHeight : start;
            index = RegisteredItems.Where(item => item.IsVisible && item.Group == group)
                .TakeWhile(item => !ReferenceEquals(item, button.Item))
                .Count(item => !ReferenceEquals(item, _dragItem));
            if (after && !ReferenceEquals(button.Item, _dragItem)) index++;
            break;
        }

        return new(group, index, new Rect(left ? 2 : ActualWidth - RailWidth + 2, Math.Max(0, y - 1), RailWidth - 4, 3));
    }
}
