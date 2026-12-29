using OhMyLockScreen.Models.Editor;
using OhMyLockScreen.Shared.Abstractions.Controls;
using OhMyLockScreen.Shared.Attributes;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;

namespace OhMyLockScreen.Controls.Editor;

public sealed partial class EditorDockPane : UserControl
{
    private EditorDockHost _host = null!;
    private EditorPanelPageBase? _page;
    private string _fallback = "";
    private long _headerToken;
    private long _actionsToken;
    private bool _hover;
    private bool _active;
    private bool _menuOpen;

    internal EditorDockItem? Item { get; private set; }

    public EditorDockPane()
    {
        InitializeComponent();
        SetContentBounds(0, 0);
    }

    // 折叠时裁剪内容，避免等分布局控件在可用宽度小于列间距时得到负尺寸。
    internal void SetContentBounds(double width, double height)
    {
        PaneContent.MinWidth = Math.Max(EditorDockLayout.MinimumWidth, width);
        PaneContent.MinHeight = Math.Max(EditorDockLayout.MinimumHeight, height);
    }

    internal void Attach(EditorDockHost host, EditorDockItem item, EditorPanelPageBase page, string name)
    {
        _host = host;
        Item = item;
        _page = page;
        _fallback = name;
        _headerToken = page.RegisterPropertyChangedCallback(EditorPanelPageBase.HeaderProperty, OnHeaderChanged);
        _actionsToken = page.RegisterPropertyChangedCallback(EditorPanelPageBase.HeaderActionsProperty, OnHeaderChanged);
        OnHeaderChanged(page, EditorPanelPageBase.HeaderProperty);
        Body.Content = page;
        Visibility = Visibility.Visible;
    }

    internal void Detach()
    {
        if (_page == null)
        {
            return;
        }

        PanelMenu.Hide();
        ClearCustomItems();
        _page.UnregisterPropertyChangedCallback(EditorPanelPageBase.HeaderProperty, _headerToken);
        _page.UnregisterPropertyChangedCallback(EditorPanelPageBase.HeaderActionsProperty, _actionsToken);
        Title.Content = PageActions.Content = Body.Content = null;
        _page = null;
        Item = null;
        _hover = _menuOpen = false;
        Visibility = Visibility.Collapsed;
    }

    private void OnHeaderChanged(DependencyObject sender, DependencyProperty property)
    {
        Title.Content = _page?.Header ?? _fallback;
        PageActions.Content = _page?.HeaderActions;
    }

    internal void SetActive(bool active)
    {
        _active = active;
        VisualStateManager.GoToState(this, active ? "Active" : "Inactive", false);
        UpdateActions();
    }

    private void UpdateActions()
    {
        var show = _active || _hover || _menuOpen;
        Actions.Opacity = show ? 1 : 0;
        Actions.IsHitTestVisible = show;
    }

    private void OnPointerEnter(object sender, PointerRoutedEventArgs args)
    {
        _hover = true;
        UpdateActions();
    }

    private void OnPointerExit(object sender, PointerRoutedEventArgs args)
    {
        _hover = false;
        UpdateActions();
    }

    private void OnMenuOpening(object sender, object args)
    {
        if (Item == null || _page == null) return;
        _menuOpen = true;
        UpdateActions();
        Pin.IsChecked = Item.IsPinned;
        Unpin.IsChecked = !Item.IsPinned;
        GrowWidth.IsEnabled = ShrinkWidth.IsEnabled = _host.CanResize(Item, horizontal: true);
        GrowHeight.IsEnabled = ShrinkHeight.IsEnabled = _host.CanResize(Item, horizontal: false);
        Maximize.Text = _host.IsMaximized(Item) ? "还原" : "最大化";
        ClearCustomItems();
        CustomSeparator.Visibility = _page.MenuItems.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        for (var i = 0; i < _page.MenuItems.Count; i++)
        {
            PanelMenu.Items.Insert(i, _page.MenuItems[i]);
        }
    }

    private void ClearCustomItems()
    {
        while (PanelMenu.Items.Count > 0 && !ReferenceEquals(PanelMenu.Items[0], CustomSeparator))
        {
            PanelMenu.Items.RemoveAt(0);
        }
    }

    private void OnMenuClosed(object sender, object args)
    {
        ClearCustomItems();
        _menuOpen = false;
        UpdateActions();
    }

    private void OnHeaderRightTapped(object sender, RightTappedRoutedEventArgs args)
    {
        PanelMenu.ShowAt(this, args.GetPosition(this));
        args.Handled = true;
    }

    private void OnPin(object sender, RoutedEventArgs args)
    {
        if (Item != null) _host.Pin(Item, ReferenceEquals(sender, Pin));
    }

    private void OnMove(object sender, RoutedEventArgs args)
    {
        if (Item != null && sender is MenuFlyoutItem { Tag: string tag } && Enum.TryParse<EditorDockGroup>(tag, out var group))
        {
            _host.Move(Item, group);
        }
    }

    private void OnResize(object sender, RoutedEventArgs args)
    {
        if (Item != null && sender is MenuFlyoutItem { Tag: string tag })
        {
            _host.ResizePanel(Item, tag.StartsWith("Width", StringComparison.Ordinal), tag.EndsWith('+') ? 32 : -32);
        }
    }

    private void OnHide(object sender, RoutedEventArgs args)
    {
        if (Item != null) _host.Toggle(Item);
    }

    private void OnRemove(object sender, RoutedEventArgs args)
    {
        if (Item != null) _host.Remove(Item);
    }

    private void OnMaximize(object sender, RoutedEventArgs args)
    {
        if (Item != null) _host.Maximize(Item);
    }

    private void OnTitlePressed(object sender, PointerRoutedEventArgs args)
    {
        if (Item != null && !args.Handled)
        {
            _host.BeginTitleDrag(Item, args);
        }
    }
}
