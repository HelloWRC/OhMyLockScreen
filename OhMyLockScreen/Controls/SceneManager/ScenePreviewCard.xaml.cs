using System.ComponentModel;
using OhMyLockScreen.Helpers.UI;
using OhMyLockScreen.Shared.Controls.UI;
using OhMyLockScreen.ViewModels;
using Windows.System;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Hosting;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using PointerDeviceType = Windows.Devices.Input.PointerDeviceType;

namespace OhMyLockScreen.Controls.SceneManager;

public sealed partial class ScenePreviewCard : UserControl
{
    [ThreadStatic]
    private static ScenePreviewCard? s_activeTouchExpandedCard;

    public static readonly DependencyProperty ItemProperty = DependencyProperty.Register(
        nameof(Item),
        typeof(SceneCardItem),
        typeof(ScenePreviewCard),
        new PropertyMetadata(null, OnItemPropertyChanged));

    private readonly UISettings _uiSettings = new();
    private SceneCardItem? _subscribedItem;
    private Uri? _loadedPreviewUri;
    private UIElement? _dismissHost;
    private PointerEventHandler? _dismissHostPointerPressedHandler;
    private ScenePreviewCardInteractionState _state;
    private bool _isLoaded;
    private bool _wasItemLoading;

    private bool IsExpanded => _state.IsExpanded;
    private bool IsItemLoading => Item?.IsLoading == true;

    public SceneCardItem? Item
    {
        get => (SceneCardItem?)GetValue(ItemProperty);
        set => SetValue(ItemProperty, value);
    }

    internal FrameworkElement CardRootElement => Surface.CardRootElement;
    internal FrameworkElement HeaderOverlayElement => Surface.HeaderOverlayElement;
    internal FrameworkElement DescriptionElement => Surface.DescriptionElement;
    internal FrameworkElement FooterOverlayElement => Surface.FooterOverlayElement;
    internal MaskedBackdropBlurBrush BackdropBrush => Surface.BackdropBrush;
    internal int CurrentLiftAnimationToken => Surface.CurrentLiftAnimationToken;
    internal int CompletedLiftAnimationToken => Surface.CompletedLiftAnimationToken;

    public event EventHandler<SceneCardItem>? Activated;
    public event EventHandler<SceneCardItem>? EditRequested;
    public event EventHandler<SceneCardItem>? PreviewRequested;
    public event EventHandler<SceneCardItem>? DesktopRequested;
    public event EventHandler<SceneCardItem>? ExportRequested;
    public event EventHandler<SceneCardItem>? DuplicateRequested;
    public event EventHandler<SceneCardItem>? OpenFolderRequested;
    public event EventHandler<SceneCardItem>? RenameRequested;
    public event EventHandler<SceneCardItem>? DeleteRequested;

    public ScenePreviewCard()
    {
        InitializeComponent();
        SecondaryViewShutdown.RegisterCleanup(this, ReleasePageHandlers);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void ReleasePageHandlers()
    {
        // WinUI 的回收池可能仍持有已移出可见区域的卡片。
        Activated = null;
        EditRequested = null;
        PreviewRequested = null;
        DesktopRequested = null;
        ExportRequested = null;
        DuplicateRequested = null;
        OpenFolderRequested = null;
        RenameRequested = null;
        DeleteRequested = null;
    }

    internal bool IsExpandedForTesting => _state.IsExpanded;
    internal bool IsTouchExpandedForTesting => _state.IsTouchExpanded;

    internal void SetInteractionStateForTesting(bool isPointerOver, bool isPressed = false, bool useTransitions = true)
    {
        ReleaseTouchExpansionOwnership();
        _state.SetForTesting(isPointerOver, isPressed);
        SyncInteractionMotion(useTransitions);
    }

    internal void SimulatePointerEnteredForTesting(PointerDeviceType deviceType, bool useTransitions = true) =>
        HandlePointerEntered(deviceType == PointerDeviceType.Touch, useTransitions);

    internal void SimulatePointerExitedForTesting(PointerDeviceType deviceType, bool useTransitions = true) =>
        HandlePointerExited(deviceType == PointerDeviceType.Touch, useTransitions);

    internal bool SimulateCardTapForTesting(PointerDeviceType deviceType, bool isInsideActionButton = false, bool useTransitions = true) =>
        HandleCardTap(deviceType == PointerDeviceType.Touch, isInsideActionButton, useTransitions);

    internal void SimulateOutsidePointerPressForTesting(bool useTransitions = true)
    {
        if (!_isLoaded || !_state.IsTouchExpanded)
        {
            ReleaseTouchExpansionOwnership();
            return;
        }

        CollapseTouchExpansion(useTransitions);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_isLoaded)
        {
            return;
        }

        _isLoaded = true;
        AttachItem(Item);
        _wasItemLoading = IsItemLoading;
        SyncLoadingState(animateReveal: false);
        SyncSelectionState(useTransitions: false);
        SyncInteractionMotion(useTransitions: false);
        UpdatePreviewImage();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        // 防护 UWP 同帧重挂投递的过期 Unloaded 事件。
        if (IsLoaded)
        {
            _isLoaded = true;
            return;
        }

        if (!_isLoaded)
        {
            return;
        }

        _isLoaded = false;
        ReleaseTouchExpansionOwnership();
        _state.Reset();

        DetachItem();
        SetActionTabStops(false);
    }

    private static void OnItemPropertyChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var card = (ScenePreviewCard)sender;
        if (!ReferenceEquals(args.OldValue, args.NewValue))
        {
            card.ReleaseTouchExpansionOwnership();
            card._state.OnItemChanged();
        }
        else
        {
            card._state.OnPointerReleasedOrCanceled();
        }

        if (card._isLoaded)
        {
            card.AttachItem(args.NewValue as SceneCardItem);
        }

        card.Bindings.Update();
        card._wasItemLoading = card.IsItemLoading;
        card.SyncLoadingState(animateReveal: false);
        card.SyncSelectionState(useTransitions: false);
        if (card._isLoaded)
        {
            card.SyncInteractionMotion(useTransitions: card.IsExpanded);
        }

        card.UpdatePreviewImage();
    }

    private void AttachItem(SceneCardItem? item)
    {
        if (ReferenceEquals(_subscribedItem, item))
        {
            return;
        }

        DetachItem();
        _subscribedItem = item;
        if (item != null)
        {
            item.PropertyChanged += OnItemPropertyChanged;
        }
    }

    private void DetachItem()
    {
        if (_subscribedItem != null)
        {
            _subscribedItem.PropertyChanged -= OnItemPropertyChanged;
            _subscribedItem = null;
        }
    }

    private void OnItemPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (string.IsNullOrEmpty(args.PropertyName) || args.PropertyName == nameof(SceneCardItem.IsLoading))
        {
            var isLoading = IsItemLoading;
            var revealed = _wasItemLoading && !isLoading;
            _wasItemLoading = isLoading;
            SyncLoadingState(animateReveal: revealed);
        }

        if (string.IsNullOrEmpty(args.PropertyName) || args.PropertyName == nameof(SceneCardItem.IsActive))
        {
            SyncSelectionState(useTransitions: true);
        }

        if (string.IsNullOrEmpty(args.PropertyName) || args.PropertyName == nameof(SceneCardItem.PreviewImageUri))
        {
            UpdatePreviewImage();
        }
    }

    private void SyncLoadingState(bool animateReveal)
    {
        var isLoading = IsItemLoading;
        IsTabStop = !isLoading;
        if (isLoading)
        {
            ReleaseTouchExpansionOwnership();
            _state.Reset();
            SetActionTabStops(false);
            if (_isLoaded)
            {
                Surface.SetInteraction(expanded: false, pressed: false, useTransitions: false);
            }

            return;
        }

        if (_isLoaded && animateReveal && _uiSettings.AnimationsEnabled)
        {
            var visual = ElementCompositionPreview.GetElementVisual(Surface);
            var compositor = visual.Compositor;
            var fade = compositor.CreateScalarKeyFrameAnimation();
            fade.Duration = SceneListMotion.EntranceOpacityDuration;
            fade.InsertKeyFrame(0.0f, 0.0f);
            fade.InsertKeyFrame(1.0f, 1.0f, compositor.CreateLinearEasingFunction());
            visual.StartAnimation("Opacity", fade);
        }
        else if (_isLoaded)
        {
            var visual = ElementCompositionPreview.GetElementVisual(Surface);
            visual.StopAnimation("Opacity");
            visual.Opacity = 1.0f;
        }
    }

    private void SyncSelectionState(bool useTransitions) =>
        VisualStateManager.GoToState(this, Item?.IsActive == true ? "Selected" : "Unselected", useTransitions);

    private void SyncInteractionMotion(bool useTransitions)
    {
        SetActionTabStops(IsExpanded);
        Surface.SetInteraction(IsExpanded, _state.IsPressed, useTransitions);
    }

    private void SetActionTabStops(bool enabled)
    {
        EditButton.IsTabStop = enabled;
        PreviewButton.IsTabStop = enabled;
        MoreButton.IsTabStop = enabled;
    }

    private void UpdatePreviewImage()
    {
        var uri = Item?.PreviewImageUri;
        if (Equals(_loadedPreviewUri, uri))
        {
            return;
        }

        _loadedPreviewUri = uri;
        if (uri == null)
        {
            PreviewImageLayer.Background = null;
            return;
        }

        var bitmap = new BitmapImage(uri)
        {
            DecodePixelWidth = 712
        };
        PreviewImageLayer.Background = new ImageBrush
        {
            ImageSource = bitmap,
            Stretch = Stretch.UniformToFill
        };
    }

    private void OnCardPointerEntered(object sender, PointerRoutedEventArgs e) =>
        HandlePointerEntered(e.Pointer.PointerDeviceType == PointerDeviceType.Touch);

    private void OnCardPointerExited(object sender, PointerRoutedEventArgs e) =>
        HandlePointerExited(e.Pointer.PointerDeviceType == PointerDeviceType.Touch);

    private void OnCardPointerPressed(object sender, PointerRoutedEventArgs e) =>
        HandlePointerPressed(IsInsideActionButton(e.OriginalSource as DependencyObject));

    private void OnCardPointerReleased(object sender, PointerRoutedEventArgs e) =>
        HandlePointerReleasedOrCanceled();

    private void OnCardPointerCanceled(object sender, PointerRoutedEventArgs e) =>
        HandlePointerReleasedOrCanceled();

    private void OnCardTapped(object sender, TappedRoutedEventArgs e)
    {
        if (HandleCardTap(
            e.PointerDeviceType == PointerDeviceType.Touch,
            IsInsideActionButton(e.OriginalSource as DependencyObject)))
        {
            e.Handled = true;
        }
    }

    private void HandlePointerEntered(bool isTouch, bool useTransitions = true)
    {
        if (IsItemLoading)
        {
            return;
        }

        if (!isTouch)
        {
            CollapseOtherTouchExpandedCard(except: this);
        }

        var changed = _state.OnPointerEntered(isTouch);
        if (!_state.IsTouchExpanded)
        {
            ReleaseTouchExpansionOwnership();
        }

        if (changed)
        {
            SyncInteractionMotion(useTransitions);
        }
    }

    private void HandlePointerExited(bool isTouch, bool useTransitions = true)
    {
        var changed = _state.OnPointerExited(isTouch);
        if (!_state.IsTouchExpanded)
        {
            ReleaseTouchExpansionOwnership();
        }

        if (changed)
        {
            SyncInteractionMotion(useTransitions);
        }
    }

    private void HandlePointerPressed(bool isInsideActionButton, bool useTransitions = true)
    {
        if (IsItemLoading)
        {
            return;
        }

        if (_state.OnPointerPressed(isInsideActionButton))
        {
            SyncInteractionMotion(useTransitions);
        }
    }

    private void HandlePointerReleasedOrCanceled(bool useTransitions = true)
    {
        if (_state.OnPointerReleasedOrCanceled())
        {
            SyncInteractionMotion(useTransitions);
        }
    }

    private bool HandleCardTap(bool isTouch, bool isInsideActionButton, bool useTransitions = true)
    {
        if (IsItemLoading)
        {
            return false;
        }

        switch (_state.OnTapped(isTouch, isInsideActionButton))
        {
            case ScenePreviewCardTapOutcome.ExpandedByTouch:
                ActivateTouchExpansion();
                SyncInteractionMotion(useTransitions);
                return true;

            case ScenePreviewCardTapOutcome.Activate:
                if (Item is { } item)
                {
                    Activated?.Invoke(this, item);
                    return true;
                }

                return false;

            default:
                return false;
        }
    }

    private void ActivateTouchExpansion()
    {
        CollapseOtherTouchExpandedCard(except: this);
        s_activeTouchExpandedCard = this;
        AttachDismissHost();
    }

    private void AttachDismissHost()
    {
        if (!_isLoaded)
        {
            return;
        }

        var host = FindDismissHost();
        if (ReferenceEquals(_dismissHost, host))
        {
            return;
        }

        DetachDismissHost();
        if (host == null)
        {
            return;
        }

        _dismissHostPointerPressedHandler ??= OnDismissHostPointerPressed;
        host.AddHandler(UIElement.PointerPressedEvent, _dismissHostPointerPressedHandler, true);
        _dismissHost = host;
    }

    private void DetachDismissHost()
    {
        if (_dismissHost != null && _dismissHostPointerPressedHandler != null)
        {
            _dismissHost.RemoveHandler(UIElement.PointerPressedEvent, _dismissHostPointerPressedHandler);
        }

        _dismissHost = null;
    }

    private void ReleaseTouchExpansionOwnership()
    {
        DetachDismissHost();
        if (ReferenceEquals(s_activeTouchExpandedCard, this))
        {
            s_activeTouchExpandedCard = null;
        }
    }

    private void CollapseTouchExpansion(bool useTransitions)
    {
        ReleaseTouchExpansionOwnership();
        if (_state.CollapseTouchExpansion() && _isLoaded)
        {
            SyncInteractionMotion(useTransitions);
        }
    }

    private static void CollapseOtherTouchExpandedCard(ScenePreviewCard? except)
    {
        var active = s_activeTouchExpandedCard;
        if (active != null && !ReferenceEquals(active, except))
        {
            active.CollapseTouchExpansion(useTransitions: true);
        }
    }

    private void OnDismissHostPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!_isLoaded || !_state.IsTouchExpanded)
        {
            ReleaseTouchExpansionOwnership();
            return;
        }

        if (IsWithinCard(e.OriginalSource as DependencyObject))
        {
            return;
        }

        CollapseTouchExpansion(useTransitions: true);
    }

    private UIElement? FindDismissHost()
    {
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362) && XamlRoot?.Content is UIElement xamlRootContent)
        {
            return xamlRootContent;
        }

        if (Window.Current?.Content is UIElement windowContent)
        {
            return windowContent;
        }

        UIElement? top = null;
        for (DependencyObject? current = this; current != null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is UIElement element)
            {
                top = element;
            }
        }

        return top;
    }

    private bool IsWithinCard(DependencyObject? source)
    {
        while (source != null)
        {
            if (ReferenceEquals(source, this))
            {
                return true;
            }

            source = VisualTreeHelper.GetParent(source);
        }

        return false;
    }

    private void OnCardKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (IsItemLoading
            || e.Key is not (VirtualKey.Enter or VirtualKey.Space)
            || IsInsideActionButton(e.OriginalSource as DependencyObject))
        {
            return;
        }

        if (Item is { } item)
        {
            e.Handled = true;
            Activated?.Invoke(this, item);
        }
    }

    private void OnCardRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (Item == null || IsItemLoading)
        {
            return;
        }

        e.Handled = true;
        GetOptionsFlyout().ShowAt(InteractionRoot, e.GetPosition(InteractionRoot));
    }

    private void OnActionButtonTapped(object sender, TappedRoutedEventArgs e) => e.Handled = true;

    private void OnMoreButtonClick(object sender, RoutedEventArgs e)
    {
        if (Item == null || IsItemLoading)
        {
            return;
        }

        GetOptionsFlyout().ShowAt(MoreButton);
    }

    private MenuFlyout GetOptionsFlyout() => (MenuFlyout)Resources["CardOptionsFlyout"];

    private void OnOptionsFlyoutOpening(object sender, object e)
    {
        var changed = _state.OnFlyoutOpening();
        SetActiveMenuItem.Text = Item?.SetActiveActionText ?? "设为锁屏";
        SetActiveMenuItem.IsEnabled = Item?.CanSetActive == true;
        DeleteMenuItem.IsEnabled = Item?.CanDelete == true;
        if (changed)
        {
            SyncInteractionMotion(useTransitions: true);
        }
    }

    private void OnOptionsFlyoutClosed(object sender, object e)
    {
        var changed = _state.OnFlyoutClosed();
        if (!_state.IsTouchExpanded)
        {
            ReleaseTouchExpansionOwnership();
        }

        if (changed)
        {
            SyncInteractionMotion(useTransitions: true);
        }
    }

    private void OnSetActiveClick(object sender, RoutedEventArgs e) => RaiseAction(Activated);
    private void OnEditClick(object sender, RoutedEventArgs e) => RaiseAction(EditRequested);
    private void OnPreviewClick(object sender, RoutedEventArgs e) => RaiseAction(PreviewRequested);
    private void OnDesktopClick(object sender, RoutedEventArgs e) => RaiseAction(DesktopRequested);
    private void OnExportClick(object sender, RoutedEventArgs e) => RaiseAction(ExportRequested);
    private void OnDuplicateClick(object sender, RoutedEventArgs e) => RaiseAction(DuplicateRequested);
    private void OnOpenFolderClick(object sender, RoutedEventArgs e) => RaiseAction(OpenFolderRequested);
    private void OnRenameClick(object sender, RoutedEventArgs e) => RaiseAction(RenameRequested);
    private void OnDeleteClick(object sender, RoutedEventArgs e) => RaiseAction(DeleteRequested);

    private void RaiseAction(EventHandler<SceneCardItem>? handler)
    {
        if (Item is { } item)
        {
            handler?.Invoke(this, item);
        }
    }

    private static bool IsInsideActionButton(DependencyObject? source)
    {
        while (source != null)
        {
            if (source is Button)
            {
                return true;
            }

            source = VisualTreeHelper.GetParent(source);
        }

        return false;
    }
}
