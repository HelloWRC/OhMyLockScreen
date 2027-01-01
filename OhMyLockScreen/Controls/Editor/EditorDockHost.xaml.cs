using CommunityToolkit.Mvvm.ComponentModel;
using FluentIcons.Common;
using OhMyLockScreen.Models.Editor;
using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Controls.Editing;
using OhMyLockScreen.Shared.Models;
using OhMyLockScreen.Shared.Models.Scripting;
using OhMyLockScreen.Views.Editor;
using OhMyLockScreen.Shared.Abstractions.Controls;
using OhMyLockScreen.Shared.Attributes;
using OhMyLockScreen.Shared.Services.Registry;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace OhMyLockScreen.Controls.Editor;

public sealed partial class EditorDockButton(EditorDockItem item, EditorPanelInfoAttribute info) : ObservableObject
{
    internal EditorDockItem Item { get; } = item;
    public string Name => info.Name;
    public Icon Icon => info.Icon;

    [ObservableProperty]
    private Visibility _separator = Visibility.Collapsed;

    [ObservableProperty]
    private double _openOpacity;

    [ObservableProperty]
    private Visibility _indicatorVisibility = Visibility.Collapsed;
}

public sealed partial class EditorDockHost : UserControl, IJsDriverEditor
{
    private readonly Dictionary<EditorDockGroup, EditorDockPane> _panes;
    private readonly Dictionary<string, EditorDockButton> _buttons = new(StringComparer.Ordinal);
    private Func<string, EditorPanelPageBase>? _resolve;
    private EditorDockLayout _layout = new();
    private EditorDockItem? _active;
    private EditorDockItem? _maximized;
    private bool _opened;

    internal event Action? InsetsChanged;
    internal event Action<EditorDockLayout>? LayoutChanged;
    internal event Action<Exception>? PanelFailed;

    public EditorDockHost()
    {
        InitializeComponent();
        _panes = new()
        {
            [EditorDockGroup.LeftTop] = LeftTop,
            [EditorDockGroup.LeftBottom] = LeftBottom,
            [EditorDockGroup.RightTop] = RightTop,
            [EditorDockGroup.RightBottom] = RightBottom,
            [EditorDockGroup.BottomLeft] = BottomLeft,
            [EditorDockGroup.BottomRight] = BottomRight
        };
        InitializeDividers();
        InitializeDragging();
        Unloaded += (_, _) =>
        {
            _resizing = null;
            if (_animationStart != 0) FinishLayout();
        };
    }

    internal void Bind(EditorPanelRegistry registry, EditorDockLayout layout, Func<string, EditorPanelPageBase> resolve)
    {
        _layout = layout;
        _resolve = resolve;
        RefreshRegistrations(registry);
    }

    internal void RefreshRegistrations(EditorPanelRegistry registry)
    {
        var panels = registry.Panels;
        if (_buttons.Count == panels.Count && panels.All(panel => _buttons.ContainsKey(panel.Info.Id)))
        {
            return;
        }

        EndDrag();
        RestoreMenu.Hide();
        RestoreMenu.Items.Clear();
        _layout.Restore(panels);
        _buttons.Clear();
        foreach (var registration in panels)
        {
            var info = registration.Info;
            _buttons.Add(info.Id, new EditorDockButton(_layout.Find(info.Id)!, info));
        }

        foreach (var pane in _panes.Values)
        {
            if (pane.Item is { } item && !_buttons.ContainsKey(item.Id))
            {
                pane.Detach();
            }
        }
        if (_active != null && !_buttons.ContainsKey(_active.Id)) _active = null;
        if (_maximized != null && !_buttons.ContainsKey(_maximized.Id)) _maximized = null;
        RefreshIcons();
        Synchronize(animate: false);
    }

    internal void Unbind()
    {
        _resizing = null;
        StopLayoutAnimation();
        EndDrag();
        RestoreMenu.Hide();
        RestoreMenu.Items.Clear();
        _resolve = null;
        _opened = false;
        _active = _maximized = null;
        _pointerPending = false;
        _pointerTarget = null;
        _buttons.Clear();
        LeftIcons.ItemsSource = RightIcons.ItemsSource = null;
        BottomLeftIcons.ItemsSource = BottomRightIcons.ItemsSource = null;
        foreach (var pane in _panes.Values)
        {
            pane.Detach();
        }
    }

    internal void OpenPanels()
    {
        if (_resolve == null) return;
        _opened = true;
        _active ??= RegisteredItems.FirstOrDefault(item => item.IsOpen && !item.IsPinned)
            ?? RegisteredItems.FirstOrDefault(item => item.IsOpen);
        Synchronize(animate: false);
    }

    private IEnumerable<EditorDockItem> RegisteredItems => _layout.Items.Where(item => _buttons.ContainsKey(item.Id));

    internal bool IsOpen(string id) =>
        _opened && _buttons.TryGetValue(id, out var button) && IsDisplayed(button.Item);

    private bool IsDisplayed(EditorDockItem item) =>
        item.IsVisible && item.IsOpen && (_maximized == null || ReferenceEquals(_maximized, item));

    private void RefreshIcons()
    {
        var buttons = RegisteredItems.Select(item => _buttons[item.Id]).ToArray();
        var visible = buttons.Where(button => button.Item.IsVisible).OrderBy(button => button.Item.Group).ToList();
        SetRail(LeftIcons, visible.Where(button => IsLeft(button.Item.Group)));
        SetRail(RightIcons, visible.Where(button => IsRight(button.Item.Group)));
        SetRail(BottomLeftIcons, visible.Where(button => button.Item.Group == EditorDockGroup.BottomLeft));
        SetRail(BottomRightIcons, visible.Where(button => button.Item.Group == EditorDockGroup.BottomRight));
        MorePanels.Visibility = Visible(visible.Count < buttons.Length);
    }

    private static void SetRail(ItemsControl rail, IEnumerable<EditorDockButton> buttons)
    {
        var items = buttons.ToList();
        for (var i = 0; i < items.Count; i++)
        {
            items[i].Separator = Visible(i > 0 && items[i - 1].Item.Group != items[i].Item.Group);
        }
        rail.ItemsSource = items;
    }

    private static Visibility Visible(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
    private static bool IsLeft(EditorDockGroup group) => group is EditorDockGroup.LeftTop or EditorDockGroup.LeftBottom;
    private static bool IsRight(EditorDockGroup group) => group is EditorDockGroup.RightTop or EditorDockGroup.RightBottom;
    private static bool IsBottom(EditorDockGroup group) => group is EditorDockGroup.BottomLeft or EditorDockGroup.BottomRight;

    private void Synchronize(bool animate = true)
    {
        if (!_opened || _resolve == null) return;

        var next = RegisteredItems.Where(IsDisplayed).ToDictionary(item => item.Group);
        // 换组或替换内容时立即让出旧插槽，普通收起则保留原内容直到动画结束。
        foreach (var (group, pane) in _panes)
        {
            if (pane.Item is { } item && (item.Group != group
                || next.TryGetValue(group, out var replacement) && !ReferenceEquals(replacement, item)))
            {
                pane.Detach();
            }
        }

        foreach (var item in next.Values)
        {
            var pane = _panes[item.Group];
            if (pane.Item != null) continue;

            try
            {
                pane.Attach(this, item, _resolve(item.Id), _buttons[item.Id].Name);
            }
            catch (Exception exception)
            {
                pane.Detach();
                item.IsOpen = false;
                _maximized = null;
                PanelFailed?.Invoke(exception);
            }
        }

        UpdateIndicators();
        ArrangePanels(animate);
    }

    private void UpdateIndicators()
    {
        foreach (var button in _buttons.Values)
        {
            var open = IsDisplayed(button.Item);
            button.OpenOpacity = open ? 1 : 0;
            button.IndicatorVisibility = Visible(open && ReferenceEquals(button.Item, _active));
        }

        foreach (var pane in _panes.Values)
        {
            pane.SetActive(_active != null && ReferenceEquals(_active, pane.Item));
        }
    }

    private void Commit(EditorDockItem? active, bool refreshIcons = false)
    {
        _active = active;
        _maximized = null;
        CloseUnpinned(active);
        if (refreshIcons) RefreshIcons();
        Synchronize();
        Save();
    }

    private void Save() => LayoutChanged?.Invoke(_layout.Snapshot());

    void IJsDriverEditor.EditDriver(ManagedObject owner, ManagedProperty property, string label) =>
        EditDriver(owner, property, label);

    internal void EditDriver(ManagedObject owner, ManagedProperty property, string label, JsDriverError? error = null)
    {
        if (!_opened || _resolve == null || !_buttons.TryGetValue(JsDriverPanel.PanelId, out var button))
        {
            return;
        }

        _layout.Show(button.Item.Id);
        Commit(button.Item, true);
        if (button.Item.IsOpen && _resolve(button.Item.Id) is JsDriverPanel panel)
        {
            panel.Edit(owner, property, label, error);
        }
    }

    private void OnIconClick(object sender, RoutedEventArgs args)
    {
        if (_dragItem == null && sender is Button { DataContext: EditorDockButton button })
        {
            Toggle(button.Item);
        }
    }

    private void OnRestoreOpening(object sender, object args)
    {
        RestoreMenu.Items.Clear();
        var template = (DataTemplate)Resources["RestoreItemTemplate"];
        foreach (var item in RegisteredItems.Where(item => !item.IsVisible))
        {
            var entry = (MenuFlyoutItem)template.LoadContent();
            entry.DataContext = _buttons[item.Id];
            RestoreMenu.Items.Add(entry);
        }
    }

    private void OnRestore(object sender, RoutedEventArgs args)
    {
        if (sender is MenuFlyoutItem { DataContext: EditorDockButton button })
        {
            _layout.Show(button.Item.Id);
            Commit(button.Item, true);
        }
    }

    internal void Toggle(EditorDockItem item)
    {
        if (IsDisplayed(item)) _layout.Toggle(item.Id);
        else _layout.Show(item.Id);
        Commit(item.IsOpen ? item : null);
    }

    internal void Move(EditorDockItem item, EditorDockGroup group, int index = -1)
    {
        _layout.Move(item.Id, group, index);
        Commit(item, true);
    }

    internal void Remove(EditorDockItem item)
    {
        _layout.Remove(item.Id);
        Commit(null, true);
    }

    internal void Pin(EditorDockItem item, bool pinned)
    {
        _layout.SetPinned(item.Id, pinned);
        Commit(item);
    }

    internal bool IsMaximized(EditorDockItem item) => ReferenceEquals(_maximized, item);

    internal void Maximize(EditorDockItem item)
    {
        _active = item;
        _maximized = IsMaximized(item) ? null : item;
        Synchronize();
    }

    private bool CloseUnpinned(EditorDockItem? keep)
    {
        var changed = false;
        foreach (var item in RegisteredItems)
        {
            if (!item.IsPinned && item.IsOpen && !ReferenceEquals(item, keep))
            {
                item.IsOpen = false;
                changed = true;
            }
        }
        return changed;
    }

    private static T? Ancestor<T>(DependencyObject? source) where T : DependencyObject
    {
        while (source != null)
        {
            if (source is T match) return match;
            source = VisualTreeHelper.GetParent(source);
        }

        return null;
    }

    private bool _pointerPending;
    private EditorDockItem? _pointerTarget;

    internal void TrackPointer(DependencyObject? source)
    {
        var target = Ancestor<EditorDockPane>(source)?.Item;
        _pointerPending = target != null || Ancestor<EditorDockHost>(source) == null;
        _pointerTarget = target;
        if (target != null)
        {
            _active = target;
            UpdateIndicators();
        }
    }

    internal void FinishPointer()
    {
        if (!_pointerPending) return;
        _pointerPending = false;
        var target = _pointerTarget;
        _pointerTarget = null;
        var resolver = _resolve;
        _ = Dispatcher.RunAsync(CoreDispatcherPriority.Low, () =>
        {
            if (ReferenceEquals(resolver, _resolve) && IsLoaded && _dragItem == null
                && (target == null || ReferenceEquals(_active, target)))
            {
                Activate(target);
            }
        });
    }

    internal void TrackFocus(DependencyObject? source)
    {
        if (_pointerPending || _dragItem != null) return;
        var target = Ancestor<EditorDockPane>(source)?.Item;
        if (target != null || Ancestor<EditorDockHost>(source) == null)
        {
            Activate(target);
        }
    }

    private void Activate(EditorDockItem? target)
    {
        if (!_opened || _maximized != null) return;
        _active = target;
        if (CloseUnpinned(target))
        {
            Synchronize();
            Save();
        }
        else
        {
            UpdateIndicators();
        }
    }
}
