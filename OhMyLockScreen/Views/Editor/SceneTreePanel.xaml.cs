using FluentIcons.Common;
using OhMyLockScreen.Shared.Abstractions.Controls;
using OhMyLockScreen.Shared.Attributes;
using OhMyLockScreen.Shared.Models.Scene;
using OhMyLockScreen.ViewModels;
using Windows.ApplicationModel.DataTransfer;
using Windows.Devices.Input;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using TreeView = Microsoft.UI.Xaml.Controls.TreeView;
using TreeViewItemInvokedEventArgs = Microsoft.UI.Xaml.Controls.TreeViewItemInvokedEventArgs;
using TreeViewItem = Microsoft.UI.Xaml.Controls.TreeViewItem;

namespace OhMyLockScreen.Views.Editor;

[EditorPanelInfo("omls.tree", "场景树", Icon.TextBulletListTree, EditorDockGroup.LeftTop, true)]
public sealed partial class SceneTreePanel : EditorPanelPageBase
{
    private SceneEditorPage _host = null!;
    private Window? _window;
    private bool _loaded;
    private SceneTreeItem? _draggedTreeItem;
    private SceneTreeItem? _hoveredTreeItem;

    private SceneEditorViewModel ViewModel => _host.ViewModel;
    internal SceneTreeItem? DraggedItem => _draggedTreeItem;
    private Rect TreeBounds => new(0, 0, SceneTree.ActualWidth, SceneTree.ActualHeight);

    public SceneTreePanel()
    {
        InitializeComponent();
        SceneTree.AddHandler(UIElement.DragOverEvent, new DragEventHandler(OnTreeDragOver), true);
        SceneTree.AddHandler(UIElement.DropEvent, new DragEventHandler(OnTreeDrop), true);
        SceneTree.AddHandler(UIElement.DragLeaveEvent, new DragEventHandler(OnTreeDragLeave), true);
        SceneTree.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnTreePointerPressed), true);
        SceneTree.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnTreeKeyDown), true);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    internal void Attach(SceneEditorPage host)
    {
        _host = host;
        ViewModel.StructureChanged += OnStructureChanged;
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        _window = Window.Current;
        _loaded = true;
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        if (IsLoaded) return;
        DetachTree();
    }

    private void DetachTree()
    {
        _loaded = false;
        _window = null;
        _host.CancelComponentDrag(this);
        ClearTreePointer();
    }

    internal void Detach()
    {
        ViewModel.StructureChanged -= OnStructureChanged;
        Bindings.StopTracking();
        Unloaded -= OnUnloaded;
        DetachTree();
        SceneTree.ItemsSource = null;
    }

    private static T? FindParent<T>(DependencyObject? child) where T : DependencyObject =>
        SceneEditorPage.FindParent<T>(child);

    private void TryAction(Action action) => _host.TryAction(action);

    private void OnAddLayerClick(object sender, RoutedEventArgs args) => TryAction(Context.AddLayer);

    private void OnStructureChanged(object? sender, EventArgs args)
    {
        if (_hoveredTreeItem != null && ViewModel.FindItem(_hoveredTreeItem.Model) == null)
        {
            SetHoveredTreeItem(null);
        }
    }

    private void OnTreeRightTapped(object sender, RightTappedRoutedEventArgs args)
    {
        var item = SceneEditorPage.FindData<SceneTreeItem>(args.OriginalSource as DependencyObject);
        if (item != null)
        {
            ViewModel.Select(item.Model);
        }

        _host.GetContextMenu("TreeContextMenu").ShowAt(SceneTree, args.GetPosition(SceneTree));
        args.Handled = true;
    }

    private void OnTreeKeyDown(object sender, KeyRoutedEventArgs args)
    {
        // The inner ListView handles navigation first. Follow its focus for single selection.
        if (!_loaded || _window?.CoreWindow is not { } window
            || args.Key is not (VirtualKey.Up or VirtualKey.Down or VirtualKey.Home or VirtualKey.End
                or VirtualKey.PageUp or VirtualKey.PageDown)
            || ((window.GetKeyState(VirtualKey.Control) | window.GetKeyState(VirtualKey.Menu)) & CoreVirtualKeyStates.Down) != 0)
        {
            return;
        }

        if (FocusManager.GetFocusedElement() is TreeViewItem row && ResolveTreeItem(row) is { } item)
        {
            ViewModel.Select(item.Model);
        }
    }

    private void OnTreeItemInvoked(TreeView sender, TreeViewItemInvokedEventArgs args)
    {
        if (_loaded && args.InvokedItem is SceneTreeItem item)
        {
            QueueEditorAction(() => ViewModel.Select(item.Model));
        }
    }

    private void OnTreeDragOver(object sender, DragEventArgs args)
    {
        if (_host.HandleFileDragOver(args))
        {
            return;
        }

        var location = _host.TryGetDraggedModel(out var model) && _loaded
            ? ResolveTreeDropLocation(args.GetPosition(SceneTree), model)
            : null;
        args.AcceptedOperation = DataPackageOperation.None;
        args.Handled = true;
        TreeDropIndicator.Visibility = Visibility.Collapsed;
        if (location is { } target)
        {
            args.AcceptedOperation = DataPackageOperation.Copy;
            ShowTreeDropIndicator(target);
            args.DragUIOverride.Caption = GetTreeDropCaption(target);
        }
    }

    private void OnTreeDragLeave(object sender, DragEventArgs args) =>
        TreeDropIndicator.Visibility = Visibility.Collapsed;

    private void OnTreeDrop(object sender, DragEventArgs args)
    {
        if (_host.IsFileDrag(args))
        {
            _host.OnMediaFileDrop(args, this);
            return;
        }

        var target = ResolveTreeDropTarget(args);
        args.Handled = true;
        if (target is not { } destination)
        {
            args.AcceptedOperation = DataPackageOperation.None;
            return;
        }

        args.AcceptedOperation = DataPackageOperation.Copy;
        CommitTreeDrop(destination);
    }

    internal void HandlePageDrop(DragEventArgs args)
    {
        if (_loaded && TreeBounds.Contains(args.GetPosition(SceneTree)))
        {
            OnTreeDrop(SceneTree, args);
        }
    }

    internal (SceneTreeItem Parent, int Index)? ResolveMediaDropTarget(DragEventArgs args, object model) =>
        ResolveTreeDropTarget(args.GetPosition(SceneTree), model);

    private void CommitTreeDrop((SceneTreeItem Parent, int Index) target, bool pointerDrop = false)
    {
        var libraryItem = _host.DraggedLibraryItem;
        var treeItem = _draggedTreeItem;
        _host.ClearDragPayload();
        if (libraryItem == null && treeItem == null)
        {
            return;
        }

        QueueEditorAction(() =>
        {
            var changed = libraryItem != null
                ? ViewModel.AddComponent(libraryItem, target.Parent, target.Index) != null
                : treeItem != null && ViewModel.MoveItem(treeItem, target.Parent, target.Index);
            if (pointerDrop && changed)
            {
                _host.FinishPanelDrop(this);
            }
        });
    }

    private (SceneTreeItem Parent, int Index)? ResolveTreeDropTarget(DragEventArgs args)
    {
        if (!_loaded || !_host.TryGetDraggedModel(out var model))
        {
            return null;
        }

        return ResolveTreeDropTarget(args.GetPosition(SceneTree), model);
    }

    private (SceneTreeItem Parent, int Index)? ResolveTreeDropTarget(Point point, object model) =>
        ResolveTreeDropLocation(point, model)?.Destination;

    private TreeDropLocation? ResolveTreeDropLocation(Point point, object model)
    {
        if (!TreeBounds.Contains(point))
        {
            return null;
        }

        foreach (var row in FindVisuals(SceneTree).OfType<TreeViewItem>())
        {
            if (row.ActualWidth <= 0 || row.ActualHeight <= 0
                || SceneTree.ItemFromContainer(row) is not SceneTreeItem target)
            {
                continue;
            }

            var bounds = row.TransformToVisual(SceneTree)
                .TransformBounds(new Rect(0, 0, row.ActualWidth, row.ActualHeight));
            if (bounds.Contains(point))
            {
                var ratio = (point.Y - bounds.Y) / bounds.Height;
                var region = target.Model is SceneSettings ? TreeDropRegion.Inside : GetTreeDropRegion(target, ratio);
                return ResolveTreeDropTarget(target, model, region) is { } destination
                    ? new TreeDropLocation(destination, target, region, bounds)
                    : null;
            }
        }

        return null;
    }

    private readonly record struct TreeDropLocation(
        (SceneTreeItem Parent, int Index) Destination,
        SceneTreeItem Target,
        TreeDropRegion Region,
        Rect Bounds);

    private static IEnumerable<FrameworkElement> FindVisuals(DependencyObject parent)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is FrameworkElement element)
            {
                yield return element;
            }

            foreach (var descendant in FindVisuals(child))
            {
                yield return descendant;
            }
        }
    }

    private void OnTreePointerPressed(object sender, PointerRoutedEventArgs args)
    {
        if (!_loaded
            || args.Pointer.PointerDeviceType == PointerDeviceType.Touch
            || FindParent<ButtonBase>(args.OriginalSource as DependencyObject) != null
            || FindParent<TreeViewItem>(args.OriginalSource as DependencyObject) is not { } row
            || SceneTree.ItemFromContainer(row) is not SceneTreeItem { Model: ComponentSettings or LayerSettings } item)
        {
            return;
        }

        _host.ArmComponentDrag(this, args, () =>
        {
            _draggedTreeItem = item;
            SetHoveredTreeItem(null);
            ViewModel.Select(item.Model);
        });
    }

    internal string? PreviewPointerDrop(PointerRoutedEventArgs args, object model)
    {
        TreeDropIndicator.Visibility = Visibility.Collapsed;
        if (!_loaded || ResolveTreeDropLocation(args.GetCurrentPoint(SceneTree).Position, model) is not { } target)
        {
            return null;
        }

        ShowTreeDropIndicator(target);
        return GetTreeDropCaption(target);
    }

    internal bool TryPointerDrop(PointerRoutedEventArgs args, object model)
    {
        if (!_loaded || ResolveTreeDropTarget(args.GetCurrentPoint(SceneTree).Position, model) is not { } target)
        {
            return false;
        }

        CommitTreeDrop(target, pointerDrop: true);
        return true;
    }

    private static string GetTreeDropCaption(TreeDropLocation location) => location.Region switch
    {
        TreeDropRegion.Before => $"移到 {location.Target.Title} 前面",
        TreeDropRegion.After => $"移到 {location.Target.Title} 后面",
        _ => $"放入 {location.Destination.Parent.Title}"
    };

    private void ShowTreeDropIndicator(TreeDropLocation location)
    {
        var row = location.Bounds;
        var top = Math.Max(row.Top, 0);
        var bottom = Math.Min(row.Bottom, SceneTree.ActualHeight);
        var inside = location.Region == TreeDropRegion.Inside;
        TreeDropIndicator.BorderThickness = inside ? new Thickness(2) : new Thickness(0, 2, 0, 0);
        TreeDropIndicator.Width = row.Width;
        TreeDropIndicator.Height = inside ? bottom - top : 2;
        Canvas.SetLeft(TreeDropIndicator, row.X);
        Canvas.SetTop(TreeDropIndicator, location.Region == TreeDropRegion.After ? bottom - 2 : top);
        TreeDropIndicator.Visibility = Visibility.Visible;
    }

    internal void ClearTreePointer()
    {
        _draggedTreeItem = null;
        SetHoveredTreeItem(null);
        TreeDropIndicator.Visibility = Visibility.Collapsed;
    }

    private void SetHoveredTreeItem(SceneTreeItem? item)
    {
        if (ReferenceEquals(_hoveredTreeItem, item))
        {
            return;
        }

        if (_hoveredTreeItem != null)
        {
            _hoveredTreeItem.IsPointerOver = false;
        }

        _hoveredTreeItem = item;
        if (_hoveredTreeItem != null)
        {
            _hoveredTreeItem.IsPointerOver = true;
        }
    }

    private SceneTreeItem? ResolveTreeItem(object sender)
    {
        if (sender is not TreeViewItem row)
        {
            return null;
        }

        try
        {
            if (SceneTree.ItemFromContainer(row) is SceneTreeItem item)
            {
                return item;
            }
        }
        catch
        {
        }

        return row.DataContext as SceneTreeItem;
    }

    private void OnTreeItemPointerEntered(object sender, PointerRoutedEventArgs args)
    {
        if (!_loaded || _draggedTreeItem != null)
        {
            return;
        }

        if (ResolveTreeItem(sender) is { } item)
        {
            SetHoveredTreeItem(item);
        }
    }

    private void OnTreeItemPointerExited(object sender, PointerRoutedEventArgs args)
    {
        if (ResolveTreeItem(sender) is { } item && ReferenceEquals(_hoveredTreeItem, item))
        {
            SetHoveredTreeItem(null);
        }
    }

    private void OnTreeItemUnloaded(object sender, RoutedEventArgs args)
    {
        if (sender is TreeViewItem row && ReferenceEquals(_hoveredTreeItem, row.DataContext))
        {
            SetHoveredTreeItem(null);
        }
    }

    private void OnSceneTreePointerExited(object sender, PointerRoutedEventArgs args) => SetHoveredTreeItem(null);

    private void OnTreeActionDoubleTapped(object sender, DoubleTappedRoutedEventArgs args) => args.Handled = true;
}
