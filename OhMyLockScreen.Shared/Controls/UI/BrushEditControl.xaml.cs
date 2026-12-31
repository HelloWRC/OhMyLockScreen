using System.Numerics;
using System.Reflection;
using Windows.Devices.Input;
using Windows.Foundation;
using Windows.Foundation.Metadata;
using Windows.Globalization.NumberFormatting;
using Windows.System;
using Windows.UI;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Automation;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using OhMyLockScreen.Shared.Controls.Editing;
using OhMyLockScreen.Shared.Controls.Scene;
using OhMyLockScreen.Shared.Helpers.UI;
using Muxc = Microsoft.UI.Xaml.Controls;
using RadialGradientBrush = Microsoft.UI.Xaml.Media.RadialGradientBrush;

namespace OhMyLockScreen.Shared.Controls.UI;

/// <summary>
/// Edits static UWP brushes. Bind Brush with Mode=TwoWay; edits assign a new instance.
/// TargetElement supplies only the painted bounds, and never has its brush changed directly.
/// </summary>
public sealed partial class BrushEditControl : UserControl, IPropertyEditor
{
    void IPropertyEditor.OnPropertyChanging(PropertyEditorContext oldContext)
    {
        CloseEditor();
        _selectedStop = -1;
    }

    void IPropertyEditor.OnPropertyChanged(PropertyEditorContext newContext)
    {
        if (_loaded) Sync();
    }

    public static readonly DependencyProperty BrushProperty = DependencyProperty.Register(
        nameof(Brush), typeof(Brush), typeof(BrushEditControl), new PropertyMetadata(null, OnBrushChanged));

    public static readonly DependencyProperty TargetElementProperty = DependencyProperty.Register(
        nameof(TargetElement), typeof(FrameworkElement), typeof(BrushEditControl), new PropertyMetadata(null, OnTargetChanged));

    public static readonly DependencyProperty BlobUriConverterProperty = DependencyProperty.Register(
        nameof(BlobUriConverter), typeof(SceneBlobUriConverter), typeof(BrushEditControl),
        new PropertyMetadata(null, OnBlobContextChanged));

    public static readonly DependencyProperty ImageBlobIdProperty = DependencyProperty.Register(
        nameof(ImageBlobId), typeof(string), typeof(BrushEditControl), new PropertyMetadata(null, OnImageBlobIdChanged));

    public static readonly DependencyProperty IsDismissBoundaryProperty = DependencyProperty.RegisterAttached(
        "IsDismissBoundary", typeof(bool), typeof(BrushEditControl), new PropertyMetadata(false));

    public static bool GetIsDismissBoundary(DependencyObject element) => (bool)element.GetValue(IsDismissBoundaryProperty);
    public static void SetIsDismissBoundary(DependencyObject element, bool value) => element.SetValue(IsDismissBoundaryProperty, value);

    public SceneBlobUriConverter? BlobUriConverter
    {
        get => (SceneBlobUriConverter?)GetValue(BlobUriConverterProperty);
        set => SetValue(BlobUriConverterProperty, value);
    }

    public string? ImageBlobId
    {
        get => (string?)GetValue(ImageBlobIdProperty);
        set => SetValue(ImageBlobIdProperty, value);
    }

    public Brush? Brush
    {
        get => (Brush?)GetValue(BrushProperty);
        set => SetValue(BrushProperty, value);
    }

    public FrameworkElement? TargetElement
    {
        get => (FrameworkElement?)GetValue(TargetElementProperty);
        set => SetValue(TargetElementProperty, value);
    }

    private readonly DispatcherTimer _collectionTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly List<(DependencyObject Source, DependencyProperty Property, long Token)> _subscriptions = [];
    private UISettings? _uiSettings;
    private readonly PointerEventHandler _scopePointerPressedHandler;
    private GradientStop[] _observedStops = [];
    private BitmapImage? _observedImage;
    private ImageBrush? _previewImage;
    private BrushGradientAdorner? _adorner;
    private UIElement? _dismissScope;
    private ScrollViewer? _scrollHost;
    private FrameworkElement? _popupLayoutRoot;
    private BrushEditorPopupDirection _popupDirection = BrushEditorPopupDirection.Left;
    private bool _popupReady;
    private string? _imageError;
    private bool _loaded;
    private bool _synchronizing;
    private bool _publishing;
    private bool _popupPositionScheduled;
    private bool _popupCloseScheduled;
    private bool _isPopupDragging;
    private bool _isPopupManuallyPositioned;
    private uint _popupDragPointerId;
    private Point _popupDragStartPointer;
    private Point _popupDragStartOrigin;
    private Point _manualPopupOrigin;
    private int _loadVersion;
    private int _popupOpenVersion;
    private int _selectedStop = -1;
    private Button? _dragHandle;
    private int _dragStop = -1;
    private uint _dragPointer;
    private double _dragGrabOffset;

    internal bool IsEditorOpen => EditorPopup?.IsOpen == true;
    internal bool IsPopupInitialized => EditorPopup != null;

    public BrushEditControl()
    {
        InitializeComponent();
        _scopePointerPressedHandler = OnDismissScopePointerPressed;
        _collectionTimer.Tick += OnCollectionTick;
    }

    private void EnsurePopup()
    {
        if (_popupReady) return;
        // x:Load 延迟创建整个弹窗。首次加载期间的控件事件不能回写当前画刷。
        FindName(nameof(EditorPopup));
        _uiSettings = new UISettings();
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362))
        {
            EditorPopupRoot.Shadow = new ThemeShadow();
            EditorPopupRoot.Translation = new Vector3(0, 0, 32);
        }
        ImagePicker.FileTypes = BrushImageImport.Extensions;
        ImagePicker.ValidateAsync = async uri => { await SceneImageDecoder.ReadSizeAsync(uri); };
        ImagePicker.PickFailed += (_, exception) => ShowError(exception.Message);
        // NumberBox supplies a local default formatter, so a style setter cannot replace it.
        var formatter = new PercentFormatter
        {
            FractionDigits = 0,
            NumberRounder = new IncrementNumberRounder
            {
                // Brush.Opacity round-trips through single precision in UWP; round the ratio before multiplying by 100.
                Increment = 0.001,
                RoundingAlgorithm = RoundingAlgorithm.RoundHalfAwayFromZero
            }
        };
        OffsetInput.NumberFormatter = new PercentFormatter
        {
            FractionDigits = 1,
            NumberRounder = new IncrementNumberRounder
            {
                // PercentFormatter rounds the underlying ratio before multiplying by 100.
                Increment = 0.001,
                RoundingAlgorithm = RoundingAlgorithm.RoundHalfAwayFromZero
            }
        };
        OpacityInput.NumberFormatter = formatter;
        TintOpacityInput.NumberFormatter = formatter;
        _popupReady = true;
    }

    private static void OnBrushChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var editor = (BrushEditControl)sender;
        editor.ImagePicker?.InvalidateSelection();
        if (!editor._publishing)
        {
            editor.CancelStripDrag();
            editor._adorner?.CancelDrag();
            editor._selectedStop = -1;
        }
        editor.Observe();
        editor.Sync();
    }

    private static void OnBlobContextChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var editor = (BrushEditControl)sender;
        editor.Observe();
        editor.Sync();
    }

    private static void OnImageBlobIdChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var editor = (BrushEditControl)sender;
        if (editor._synchronizing || editor.Brush is not ImageBrush)
        {
            return;
        }

        editor.Edit(copy =>
        {
            var imageCopy = (ImageBrush)copy;
            imageCopy.ImageSource = null;
            SceneImageBrush.SetBlobId(imageCopy, (string?)args.NewValue);
        });
    }

    private static void OnTargetChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var editor = (BrushEditControl)sender;
        if (args.NewValue == null && editor.IsEditorOpen) editor.CloseEditor();
        editor.ImagePicker?.InvalidateSelection();
        editor._adorner?.Dispose();
        editor._adorner = null;
        editor.UpdateAdorner();
    }

    private async void OnLoaded(object sender, RoutedEventArgs args)
    {
        var version = ++_loadVersion;
        // Selecting a Segmented item during the parent Loaded event can precede its native container setup.
        await Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
        {
            if (version != _loadVersion)
            {
                return;
            }

            _loaded = true;
            Observe();
            Sync();
        });
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        _loaded = false;
        ++_loadVersion;
        CloseEditor();
        _collectionTimer.Stop();
        CancelStripDrag();
        Unobserve();
        FilledSwatch.Background = null;
        if (_popupReady) ImagePreviewSurface.Fill = null;
        _adorner?.Dispose();
        _adorner = null;
    }

    private void OnActualThemeChanged(FrameworkElement sender, object args)
    {
        if (IsEditorOpen)
        {
            EditorPopupRoot.RequestedTheme = ActualTheme;
        }
    }

    internal void OpenEditor()
    {
        if (!_loaded)
        {
            return;
        }

        if (IsEditorOpen)
        {
            SchedulePopupPositionUpdate();
            return;
        }

        EnsurePopup();
        EditorPopupRoot.RequestedTheme = ActualTheme;
        Sync(opening: true);
        AttachPopupTracking();
        UpdatePopupPosition(useFallbackHeight: true);
        PreparePopupEntrance();
        EditorPopup.IsOpen = true;
    }

    internal void CloseEditor()
    {
        if (!_popupReady) return;
        ++_popupOpenVersion;
        _popupPositionScheduled = false;
        _popupCloseScheduled = false;
        CancelPopupDrag();
        _isPopupManuallyPositioned = false;
        ResetPopupEntrance();
        DetachPopupTracking();
        CancelStripDrag();
        ImagePicker.InvalidateSelection();
        if (EditorPopup.IsOpen)
        {
            EditorPopup.IsOpen = false;
        }
        UpdateAdorner();
    }

    private void OnTriggerButtonClick(object sender, RoutedEventArgs args)
    {
        if (IsEditorOpen)
        {
            CloseEditor();
        }
        else
        {
            OpenEditor();
        }
    }

    private void OnClosePopupClick(object sender, RoutedEventArgs args)
    {
        CloseEditor();
        TriggerButton.Focus(FocusState.Programmatic);
    }

    private void OnPopupKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (!args.Handled && args.Key == VirtualKey.Escape && IsEditorOpen)
        {
            args.Handled = true;
            CloseEditor();
            TriggerButton.Focus(FocusState.Keyboard);
        }
    }

    private async void OnEditorPopupOpened(object sender, object args)
    {
        var version = ++_popupOpenVersion;
        AttachPopupTracking();
        EditorPopupRoot.RequestedTheme = ActualTheme;
        StartPopupEntrance();

        // Allow controls inside the newly opened popup (e.g. Segmented and StopStrip) to finish template and layout setup.
        await Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
        {
            if (version != _popupOpenVersion || !_loaded || !EditorPopup.IsOpen)
            {
                return;
            }

            Sync();
            UpdatePopupPosition(useFallbackHeight: false);
            UpdateAdorner();
        });
    }

    private void OnEditorPopupClosed(object sender, object args)
    {
        ++_popupOpenVersion;
        _popupPositionScheduled = false;
        _popupCloseScheduled = false;
        CancelPopupDrag();
        _isPopupManuallyPositioned = false;
        ResetPopupEntrance();
        DetachPopupTracking();
        CancelStripDrag();
        ImagePicker.InvalidateSelection();
        ImagePreviewSurface.Fill = null;
        UpdateAdorner();
    }

    private void OnPopupHeaderPointerPressed(object sender, PointerRoutedEventArgs args)
    {
        if (!EditorPopup.IsOpen || _isPopupDragging || IsWithin(args.OriginalSource as DependencyObject, ClosePopupButton))
        {
            return;
        }

        var point = args.GetCurrentPoint(PopupHeader);
        var isPrimary = args.Pointer.PointerDeviceType == PointerDeviceType.Mouse
            ? point.Properties.IsLeftButtonPressed
            : point.IsInContact;
        if (!isPrimary)
        {
            return;
        }

        var root = _popupLayoutRoot ?? FindRoot(this);
        if (root == null || root.ActualWidth <= 0 || root.ActualHeight <= 0)
        {
            return;
        }

        if (!PopupHeader.CapturePointer(args.Pointer))
        {
            return;
        }

        ResetPopupEntrance();
        var controlOrigin = TransformToVisual(root).TransformPoint(new Point(0, 0));
        _isPopupDragging = true;
        _popupDragPointerId = args.Pointer.PointerId;
        _popupDragStartPointer = args.GetCurrentPoint(root).Position;
        _popupDragStartOrigin = new Point(
            controlOrigin.X + EditorPopup.HorizontalOffset,
            controlOrigin.Y + EditorPopup.VerticalOffset);
        args.Handled = true;
    }

    private void OnPopupHeaderPointerMoved(object sender, PointerRoutedEventArgs args)
    {
        if (!_isPopupDragging || args.Pointer.PointerId != _popupDragPointerId || !EditorPopup.IsOpen)
        {
            return;
        }

        var root = _popupLayoutRoot ?? FindRoot(this);
        if (root == null || root.ActualWidth <= 0 || root.ActualHeight <= 0)
        {
            CancelPopupDrag();
            return;
        }

        try
        {
            var pointer = args.GetCurrentPoint(root).Position;
            var rawOrigin = new Point(
                _popupDragStartOrigin.X + (pointer.X - _popupDragStartPointer.X),
                _popupDragStartOrigin.Y + (pointer.Y - _popupDragStartPointer.Y));

            var popupWidth = EditorPopupRoot.ActualWidth > 0
                ? EditorPopupRoot.ActualWidth
                : double.IsFinite(EditorPopupRoot.Width) && EditorPopupRoot.Width > 0 ? EditorPopupRoot.Width : 336;
            var popupHeight = EditorPopupRoot.ActualHeight > 0 ? EditorPopupRoot.ActualHeight : 160;
            var clamped = BrushEditorPopupLayout.ClampPosition(
                rawOrigin,
                new Size(popupWidth, popupHeight),
                new Size(root.ActualWidth, root.ActualHeight));

            _manualPopupOrigin = clamped;
            _isPopupManuallyPositioned = true;

            var controlOrigin = TransformToVisual(root).TransformPoint(new Point(0, 0));
            var horizontalOffset = Math.Round(clamped.X - controlOrigin.X);
            var verticalOffset = Math.Round(clamped.Y - controlOrigin.Y);
            if (BrushEditorPopupLayout.NeedsUpdate(EditorPopup.HorizontalOffset, horizontalOffset))
            {
                EditorPopup.HorizontalOffset = horizontalOffset;
            }
            if (BrushEditorPopupLayout.NeedsUpdate(EditorPopup.VerticalOffset, verticalOffset))
            {
                EditorPopup.VerticalOffset = verticalOffset;
            }
            args.Handled = true;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            System.Diagnostics.Debug.WriteLine(exception);
            CancelPopupDrag();
        }
    }

    private void OnPopupHeaderPointerReleased(object sender, PointerRoutedEventArgs args)
    {
        if (_isPopupDragging && args.Pointer.PointerId == _popupDragPointerId)
        {
            CancelPopupDrag();
            args.Handled = true;
        }
    }

    private void OnPopupHeaderPointerCanceled(object sender, PointerRoutedEventArgs args)
    {
        if (_isPopupDragging && args.Pointer.PointerId == _popupDragPointerId)
        {
            CancelPopupDrag();
        }
    }

    private void OnPopupHeaderPointerCaptureLost(object sender, PointerRoutedEventArgs args)
    {
        if (_isPopupDragging && args.Pointer.PointerId == _popupDragPointerId)
        {
            CancelPopupDrag();
        }
    }

    private void CancelPopupDrag()
    {
        if (!_isPopupDragging)
        {
            return;
        }

        _isPopupDragging = false;
        PopupHeader.ReleasePointerCaptures();
    }

    private (double X, double Y) PopupEntranceOffset() => _popupDirection switch
    {
        BrushEditorPopupDirection.Left => (16, 0),
        BrushEditorPopupDirection.Right => (-16, 0),
        BrushEditorPopupDirection.Below => (0, -12),
        _ => (0, 12)
    };

    private void PreparePopupEntrance()
    {
        PopupEnterStoryboard.Stop();
        if (_uiSettings?.AnimationsEnabled != true)
        {
            EditorPopupRoot.Opacity = 1;
            EditorPopupTransform.X = 0;
            EditorPopupTransform.Y = 0;
            return;
        }

        var (offsetX, offsetY) = PopupEntranceOffset();
        PopupEnterXFrom.Value = offsetX;
        PopupEnterYFrom.Value = offsetY;
        EditorPopupRoot.Opacity = 0;
        EditorPopupTransform.X = offsetX;
        EditorPopupTransform.Y = offsetY;
    }

    private void StartPopupEntrance()
    {
        if (_uiSettings?.AnimationsEnabled != true)
        {
            ResetPopupEntrance();
            return;
        }

        var (offsetX, offsetY) = PopupEntranceOffset();
        PopupEnterXFrom.Value = offsetX;
        PopupEnterYFrom.Value = offsetY;
        PopupEnterStoryboard.Begin();
    }

    private void ResetPopupEntrance()
    {
        PopupEnterStoryboard.Stop();
        EditorPopupRoot.Opacity = 1;
        EditorPopupTransform.X = 0;
        EditorPopupTransform.Y = 0;
    }

    private void OnPopupRootSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (EditorPopup.IsOpen)
        {
            SchedulePopupPositionUpdate();
        }
    }

    private void AttachPopupTracking()
    {
        var scope = ResolveDismissScope();
        if (!ReferenceEquals(_dismissScope, scope))
        {
            _dismissScope?.RemoveHandler(PointerPressedEvent, _scopePointerPressedHandler);
            _dismissScope = scope;
            _dismissScope?.AddHandler(PointerPressedEvent, _scopePointerPressedHandler, true);
        }

        var scrollHost = FindAncestorScrollViewer();
        if (!ReferenceEquals(_scrollHost, scrollHost))
        {
            if (_scrollHost != null)
            {
                _scrollHost.ViewChanged -= OnScrollHostViewChanged;
            }
            _scrollHost = scrollHost;
            if (_scrollHost != null)
            {
                _scrollHost.ViewChanged += OnScrollHostViewChanged;
            }
        }

        var root = FindRoot(this);
        if (!ReferenceEquals(_popupLayoutRoot, root))
        {
            if (_popupLayoutRoot != null)
            {
                _popupLayoutRoot.SizeChanged -= OnPopupRootViewportSizeChanged;
                _popupLayoutRoot.LayoutUpdated -= OnPopupLayoutUpdated;
            }
            _popupLayoutRoot = root;
            if (_popupLayoutRoot != null)
            {
                _popupLayoutRoot.SizeChanged += OnPopupRootViewportSizeChanged;
                _popupLayoutRoot.LayoutUpdated += OnPopupLayoutUpdated;
            }
        }
    }

    private void DetachPopupTracking()
    {
        if (_dismissScope != null)
        {
            _dismissScope.RemoveHandler(PointerPressedEvent, _scopePointerPressedHandler);
            _dismissScope = null;
        }

        if (_scrollHost != null)
        {
            _scrollHost.ViewChanged -= OnScrollHostViewChanged;
            _scrollHost = null;
        }

        if (_popupLayoutRoot != null)
        {
            _popupLayoutRoot.SizeChanged -= OnPopupRootViewportSizeChanged;
            _popupLayoutRoot.LayoutUpdated -= OnPopupLayoutUpdated;
            _popupLayoutRoot = null;
        }
    }

    private ScrollViewer? FindAncestorScrollViewer()
    {
        for (var current = GetAncestor(this); current != null; current = GetAncestor(current))
        {
            if (current is ScrollViewer scrollViewer)
            {
                return scrollViewer;
            }
        }
        return null;
    }

    private UIElement? ResolveDismissScope()
    {
        UIElement? scrollFallback = null;
        UIElement? containerFallback = null;
        DependencyObject? current = GetAncestor(this);
        while (current != null)
        {
            if (current is UIElement element)
            {
                if (GetIsDismissBoundary(element))
                {
                    return element;
                }
                if (scrollFallback == null && element is ScrollViewer)
                {
                    scrollFallback = element;
                }
                if (containerFallback == null && element is Panel or UserControl)
                {
                    containerFallback = element;
                }
            }
            current = GetAncestor(current);
        }
        return scrollFallback ?? containerFallback;
    }

    private static DependencyObject? GetAncestor(DependencyObject element) =>
        VisualTreeHelper.GetParent(element) ?? (element as FrameworkElement)?.Parent;

    private void OnDismissScopePointerPressed(object sender, PointerRoutedEventArgs args)
    {
        if (!EditorPopup.IsOpen)
        {
            return;
        }

        var source = args.OriginalSource as DependencyObject;
        if (IsWithin(source, this) || IsWithin(source, EditorPopupRoot))
        {
            return;
        }

        CloseEditor();
    }

    private void OnScrollHostViewChanged(object? sender, ScrollViewerViewChangedEventArgs args)
    {
        if (EditorPopup.IsOpen)
        {
            SchedulePopupPositionUpdate();
        }
    }

    private void OnPopupRootViewportSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (EditorPopup.IsOpen)
        {
            SchedulePopupPositionUpdate();
        }
    }

    private void OnPopupLayoutUpdated(object? sender, object args)
    {
        if (!EditorPopup.IsOpen || _isPopupDragging)
        {
            return;
        }

        // Never mutate Popup offsets, MaxHeight, IsOpen, or call Measure synchronously inside LayoutUpdated,
        // otherwise UWP marks layout dirty again and throws LayoutCycleException.
        var root = _popupLayoutRoot ?? FindRoot(this);
        if (root == null || root.ActualWidth <= 0 || root.ActualHeight <= 0)
        {
            return;
        }

        if (!IsEffectivelyVisible(root))
        {
            SchedulePopupClose();
            return;
        }

        if (TryComputePopupMetrics(root, useFallbackHeight: false, out var maxHeight, out var horizontalOffset, out var verticalOffset)
            && (BrushEditorPopupLayout.NeedsUpdate(EditorPopupRoot.MaxHeight, maxHeight)
                || BrushEditorPopupLayout.NeedsUpdate(EditorPopup.HorizontalOffset, horizontalOffset)
                || BrushEditorPopupLayout.NeedsUpdate(EditorPopup.VerticalOffset, verticalOffset)))
        {
            SchedulePopupPositionUpdate();
        }
    }

    private void SchedulePopupPositionUpdate()
    {
        if (_popupPositionScheduled || !_loaded || !EditorPopup.IsOpen)
        {
            return;
        }

        _popupPositionScheduled = true;
        var version = _popupOpenVersion;
        _ = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
        {
            _popupPositionScheduled = false;
            if (version != _popupOpenVersion || !_loaded || !EditorPopup.IsOpen)
            {
                return;
            }

            UpdatePopupPosition(useFallbackHeight: false);
        });
    }

    private void SchedulePopupClose()
    {
        if (_popupCloseScheduled || !EditorPopup.IsOpen)
        {
            return;
        }

        _popupCloseScheduled = true;
        var version = _popupOpenVersion;
        _ = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
        {
            _popupCloseScheduled = false;
            if (version != _popupOpenVersion || !EditorPopup.IsOpen)
            {
                return;
            }

            CloseEditor();
        });
    }

    private void UpdatePopupPosition(bool useFallbackHeight)
    {
        var root = _popupLayoutRoot ?? FindRoot(this);
        if (root == null || root.ActualWidth <= 0 || root.ActualHeight <= 0)
        {
            return;
        }

        if (EditorPopup.IsOpen && !IsEffectivelyVisible(root))
        {
            CloseEditor();
            return;
        }

        if (!TryComputePopupMetrics(root, useFallbackHeight, out var maxHeight, out var horizontalOffset, out var verticalOffset))
        {
            return;
        }

        if (BrushEditorPopupLayout.NeedsUpdate(EditorPopupRoot.MaxHeight, maxHeight))
        {
            EditorPopupRoot.MaxHeight = maxHeight;
        }

        if (BrushEditorPopupLayout.NeedsUpdate(EditorPopup.HorizontalOffset, horizontalOffset))
        {
            EditorPopup.HorizontalOffset = horizontalOffset;
        }

        if (BrushEditorPopupLayout.NeedsUpdate(EditorPopup.VerticalOffset, verticalOffset))
        {
            EditorPopup.VerticalOffset = verticalOffset;
        }
    }

    private bool TryComputePopupMetrics(
        FrameworkElement root,
        bool useFallbackHeight,
        out double maxHeight,
        out double horizontalOffset,
        out double verticalOffset)
    {
        maxHeight = 0;
        horizontalOffset = 0;
        verticalOffset = 0;

        try
        {
            var rootSize = new Size(root.ActualWidth, root.ActualHeight);
            maxHeight = Math.Round(Math.Max(BrushEditorPopupLayout.MinMaxHeight, rootSize.Height - BrushEditorPopupLayout.DefaultMargin * 2));

            var popupWidth = EditorPopupRoot.ActualWidth > 0
                ? EditorPopupRoot.ActualWidth
                : double.IsFinite(EditorPopupRoot.Width) && EditorPopupRoot.Width > 0 ? EditorPopupRoot.Width : 336;

            double popupHeight;
            if (EditorPopupRoot.ActualHeight > 0)
            {
                popupHeight = EditorPopupRoot.ActualHeight;
            }
            else if (useFallbackHeight)
            {
                popupHeight = EditorPopupRoot.DesiredSize.Height > 0 ? EditorPopupRoot.DesiredSize.Height : 160;
            }
            else
            {
                return false;
            }

            var controlOrigin = TransformToVisual(root).TransformPoint(new Point(0, 0));
            Point targetOrigin;
            if (_isPopupManuallyPositioned)
            {
                targetOrigin = BrushEditorPopupLayout.ClampPosition(
                    _manualPopupOrigin,
                    new Size(popupWidth, popupHeight),
                    rootSize);
                _manualPopupOrigin = targetOrigin;
            }
            else
            {
                var anchorBounds = TriggerButton.TransformToVisual(root)
                    .TransformBounds(new Rect(0, 0, TriggerButton.ActualWidth, TriggerButton.ActualHeight));

                Rect? scopeBounds = null;
                if (_dismissScope is FrameworkElement scopeElement && scopeElement.ActualWidth > 0 && scopeElement.ActualHeight > 0)
                {
                    scopeBounds = scopeElement.TransformToVisual(root)
                        .TransformBounds(new Rect(0, 0, scopeElement.ActualWidth, scopeElement.ActualHeight));
                }

                var placement = BrushEditorPopupLayout.Compute(
                    anchorBounds,
                    scopeBounds,
                    new Size(popupWidth, popupHeight),
                    rootSize);

                _popupDirection = placement.Direction;
                targetOrigin = new Point(placement.X, placement.Y);
            }

            horizontalOffset = Math.Round(targetOrigin.X - controlOrigin.X);
            verticalOffset = Math.Round(targetOrigin.Y - controlOrigin.Y);
            return double.IsFinite(horizontalOffset) && double.IsFinite(verticalOffset);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            // Element can detach from the visual tree between layout updates.
            System.Diagnostics.Debug.WriteLine(exception);
            return false;
        }
    }

    private bool IsEffectivelyVisible(FrameworkElement root)
    {
        if (!_loaded || ActualWidth <= 0 || ActualHeight <= 0 || Visibility != Visibility.Visible)
        {
            return false;
        }

        for (DependencyObject? current = this; current != null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is FrameworkElement element && element.Visibility != Visibility.Visible)
            {
                return false;
            }
            if (ReferenceEquals(current, root))
            {
                return true;
            }
        }
        return false;
    }

    private static FrameworkElement? FindRoot(FrameworkElement element)
    {
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362) && element.XamlRoot?.Content is FrameworkElement root)
        {
            return root;
        }
        DependencyObject current = element;
        while (VisualTreeHelper.GetParent(current) is { } parent)
        {
            current = parent;
        }
        return ReferenceEquals(current, Window.Current?.Content) ? current as FrameworkElement : null;
    }

    private static bool IsWithin(DependencyObject? element, DependencyObject ancestor)
    {
        for (var current = element; current != null; current = VisualTreeHelper.GetParent(current))
        {
            if (ReferenceEquals(current, ancestor))
            {
                return true;
            }
        }
        return false;
    }

    private void OnCollectionTick(object? sender, object args)
    {
        var stops = BrushEditorOperations.Stops(Brush);
        if (stops != null && !_observedStops.SequenceEqual(stops))
        {
            CancelStripDrag();
            _adorner?.CancelDrag();
            var selected = _selectedStop >= 0 && _selectedStop < _observedStops.Length ? _observedStops[_selectedStop] : null;
            if (selected != null && stops.IndexOf(selected) is var index && index >= 0)
            {
                _selectedStop = index;
            }
            Observe();
            Sync();
        }
        UpdateAdorner();
    }

    private void Observe()
    {
        Unobserve();
        if (!_loaded || Brush == null || BrushEditorOperations.Kind(Brush) == BrushEditorKind.Unsupported)
        {
            return;
        }
        var seen = new HashSet<DependencyObject>();
        void Watch(DependencyObject? source)
        {
            if (source == null || !seen.Add(source))
            {
                return;
            }
            foreach (var property in source.GetType().GetProperties(BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy))
            {
                if (source is AcrylicBrush && property.Name == "TintLuminosityOpacityProperty"
                    && !ApiInformation.IsPropertyPresent("Windows.UI.Xaml.Media.AcrylicBrush", "TintLuminosityOpacity"))
                {
                    continue;
                }
                if (property.PropertyType == typeof(DependencyProperty) && property.GetValue(null) is DependencyProperty identifier)
                {
                    var token = source.RegisterPropertyChangedCallback(identifier, OnObservedPropertyChanged);
                    _subscriptions.Add((source, identifier, token));
                }
            }
            if (source is TransformGroup group)
            {
                foreach (var child in group.Children)
                {
                    Watch(child);
                }
            }
        }
        Watch(Brush);
        Watch(Brush.Transform);
        Watch(Brush.RelativeTransform);
        if (BrushEditorOperations.Stops(Brush) is { } stops)
        {
            _observedStops = stops.ToArray();
            foreach (var stop in stops)
            {
                Watch(stop);
            }
        }
        if (Brush is ImageBrush image)
        {
            _previewImage = (ImageBrush?)SceneImageBrush.Resolve(image, BlobUriConverter);
            Watch(image.ImageSource);
            if (_previewImage?.ImageSource is BitmapImage bitmap)
            {
                _observedImage = bitmap;
                bitmap.ImageOpened += OnImageOpened;
                bitmap.ImageFailed += OnImageFailed;
            }
        }
    }

    private void Unobserve()
    {
        _imageError = null;
        foreach (var (source, property, token) in _subscriptions)
        {
            source.UnregisterPropertyChangedCallback(property, token);
        }
        _subscriptions.Clear();
        _observedStops = [];
        _previewImage = null;
        if (_observedImage != null)
        {
            _observedImage.ImageOpened -= OnImageOpened;
            _observedImage.ImageFailed -= OnImageFailed;
            _observedImage = null;
        }
    }

    private void OnObservedPropertyChanged(DependencyObject sender, DependencyProperty property)
    {
        ImagePicker?.InvalidateSelection();
        Observe();
        Sync();
    }

    private void OnImageOpened(object sender, RoutedEventArgs args)
    {
        _imageError = null;
        Sync();
    }

    private void OnImageFailed(object sender, ExceptionRoutedEventArgs args)
    {
        _imageError = args.ErrorMessage;
        Sync();
    }

    private void Sync(bool opening = false)
    {
        if (!_loaded || _synchronizing)
        {
            return;
        }
        _synchronizing = true;
        try
        {
            var kind = BrushEditorOperations.Kind(Brush);
            var gradient = kind is BrushEditorKind.Linear or BrushEditorKind.Radial;
            if (gradient)
            {
                _collectionTimer.Start();
            }
            else
            {
                _collectionTimer.Stop();
            }
            ImageBlobId = Brush is ImageBrush source ? SceneImageBrush.GetBlobId(source) : null;
            UpdateTriggerSummary();
            if (!opening && !IsEditorOpen) return;

            TypeSelector.SelectedIndex = (int)kind;
            var supported = kind is not BrushEditorKind.None and not BrushEditorKind.Unsupported;
            Picker.Visibility = Visible(kind is BrushEditorKind.Solid or BrushEditorKind.Acrylic || gradient);
            GradientPanel.Visibility = Visible(gradient);
            ImagePanel.Visibility = Visible(kind == BrushEditorKind.Image);
            if (kind == BrushEditorKind.Acrylic && AcrylicColorSelector == null)
            {
                FindName(nameof(AcrylicColorSelector));
            }
            FallbackCheckBox.Visibility = TintOpacityRow.Visibility = Visible(kind == BrushEditorKind.Acrylic);
            if (AcrylicColorSelector != null) AcrylicColorSelector.Visibility = FallbackCheckBox.Visibility;
            OpacityRow.Visibility = Visible(supported);
            ErrorText.Visibility = Visible(kind == BrushEditorKind.Unsupported);
            ErrorText.Text = kind == BrushEditorKind.Unsupported ? $"不支持编辑 {Brush!.GetType().Name}，请选择其他笔刷类型。" : "";
            OpacityInput.Value = Brush?.Opacity ?? 1;
            var stops = BrushEditorOperations.Stops(Brush);
            _selectedStop = stops?.Count > 0 ? Math.Clamp(_selectedStop, 0, stops.Count - 1) : -1;
            OffsetInput.IsEnabled = _selectedStop >= 0;
            OffsetInput.Value = _selectedStop >= 0 ? stops![_selectedStop].Offset : 0;
            Picker.IsEnabled = !gradient || _selectedStop >= 0;
            Picker.Color = Brush switch
            {
                SolidColorBrush solid => solid.Color,
                AcrylicBrush acrylic => AcrylicColorSelector?.SelectedIndex == 1 ? acrylic.FallbackColor : acrylic.TintColor,
                _ => _selectedStop >= 0 ? stops![_selectedStop].Color : BrushEditorOperations.White
            };
            if (Brush is AcrylicBrush value)
            {
                TintOpacityInput.Value = value.TintOpacity;
                FallbackCheckBox.IsChecked = value.AlwaysUseFallback;
            }
            if (Brush is ImageBrush image)
            {
                ImagePreviewSurface.Fill = _previewImage;
                EmptyImageText.Text = ImageBlobId == null ? "请选择图片" : "无法显示图片";
                EmptyImageText.Visibility = Visible(_previewImage?.ImageSource == null || _imageError != null);
                if (_imageError != null) ShowError(_imageError);
                StretchSelector.SelectedIndex = (int)image.Stretch;
            }
            else
            {
                ImagePreviewSurface.Fill = null;
            }
            foreach (var child in EditorPanel.Children.OfType<FrameworkElement>().Where(child => child != TypeSelector))
            {
                // UWP StackPanel.Spacing also leaves gaps for collapsed sections.
                child.Margin = child.Visibility == Visibility.Visible ? new Thickness(0, 8, 0, 0) : new Thickness();
            }
            UpdateStopStrip();
            if (EditorPopup.IsOpen)
            {
                SchedulePopupPositionUpdate();
            }
            UpdateAdorner();
        }
        finally
        {
            _synchronizing = false;
        }
    }

    private void UpdateTriggerSummary()
    {
        var summary = BrushEditorOperations.FormatSummary(Brush);
        SummaryText.Text = summary;
        AutomationProperties.SetName(TriggerButton, $"编辑笔刷，当前：{summary}");
        var previewBrush = BrushEditorOperations.CreatePreviewBrush(Brush, _previewImage);
        FilledSwatch.Background = previewBrush;
        FilledSwatch.Visibility = Visible(previewBrush != null);
        EmptySwatchBorder.Visibility = Visible(previewBrush == null);
    }

    private static Visibility Visible(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    private void Publish(Brush? value)
    {
        _publishing = true;
        try
        {
            Brush = value;
        }
        finally
        {
            _publishing = false;
        }
    }

    internal void Edit(Action<Brush> change)
    {
        if (!_loaded || !IsEditorOpen || _synchronizing || Brush == null || BrushEditorOperations.Kind(Brush) == BrushEditorKind.Unsupported)
        {
            return;
        }
        try
        {
            Publish(BrushEditorOperations.Edit(Brush, change));
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
        {
            ShowError(exception.Message);
        }
    }

    private void OnTypeChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_synchronizing || !IsEditorOpen || !_loaded || TypeSelector.SelectedIndex < 0
            || (int)BrushEditorOperations.Kind(Brush) == TypeSelector.SelectedIndex)
        {
            return;
        }
        CancelStripDrag();
        _adorner?.CancelDrag();
        _selectedStop = -1;
        Publish(BrushEditorOperations.Create((BrushEditorKind)TypeSelector.SelectedIndex, Brush?.Opacity ?? 1));
    }

    private void OnColorChanged(Muxc.ColorPicker sender, Muxc.ColorChangedEventArgs args) => Edit(copy =>
    {
        switch (copy)
        {
            case SolidColorBrush solid:
                solid.Color = args.NewColor;
                break;
            case AcrylicBrush acrylic when AcrylicColorSelector?.SelectedIndex == 1:
                acrylic.FallbackColor = args.NewColor;
                break;
            case AcrylicBrush acrylic:
                acrylic.TintColor = args.NewColor;
                break;
            default:
                if (BrushEditorOperations.Stops(copy) is { } stops && _selectedStop >= 0 && _selectedStop < stops.Count)
                {
                    stops[_selectedStop].Color = args.NewColor;
                }
                break;
        }
    });

    private void OnAcrylicColorChanged(object sender, SelectionChangedEventArgs args) => Sync();
    private void OnOpacityChanged(Muxc.NumberBox sender, Muxc.NumberBoxValueChangedEventArgs args)
    {
        if (double.IsFinite(args.NewValue))
        {
            Edit(copy => copy.Opacity = Math.Clamp(args.NewValue, 0, 1));
        }
    }

    private void OnTintOpacityChanged(Muxc.NumberBox sender, Muxc.NumberBoxValueChangedEventArgs args)
    {
        if (Brush is AcrylicBrush && double.IsFinite(args.NewValue))
        {
            Edit(copy => ((AcrylicBrush)copy).TintOpacity = Math.Clamp(args.NewValue, 0, 1));
        }
    }

    private void OnFallbackChanged(object sender, RoutedEventArgs args)
    {
        if (Brush is AcrylicBrush)
        {
            Edit(copy => ((AcrylicBrush)copy).AlwaysUseFallback = FallbackCheckBox.IsChecked == true);
        }
    }
    private void OnStretchChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_popupReady && Brush is ImageBrush && StretchSelector.SelectedIndex >= 0)
        {
            Edit(copy => ((ImageBrush)copy).Stretch = (Stretch)StretchSelector.SelectedIndex);
        }
    }

    private void OnOffsetChanged(Muxc.NumberBox sender, Muxc.NumberBoxValueChangedEventArgs args)
    {
        if (!_synchronizing && double.IsFinite(args.NewValue))
        {
            SetStopOffset(_selectedStop, args.NewValue);
        }
    }

    internal int SelectedStop => _selectedStop;
    internal void SelectStop(int index)
    {
        _selectedStop = index;
        Sync();
    }

    internal void SetStopOffset(int index, double offset)
    {
        if (BrushEditorOperations.Stops(Brush) is { } stops && index >= 0 && index < stops.Count)
        {
            _selectedStop = index;
            Publish(BrushEditorOperations.SetOffset(Brush!, index, offset));
        }
    }

    internal void AddStop(double offset)
    {
        if (BrushEditorOperations.Stops(Brush) is { } stops)
        {
            _selectedStop = stops.Count;
            Publish(BrushEditorOperations.AddStop(Brush!, offset));
        }
    }

    internal void DeleteStop(int index)
    {
        if (BrushEditorOperations.Stops(Brush) is { } stops && index >= 0 && index < stops.Count)
        {
            CancelStripDrag();
            _adorner?.CancelDrag();
            _selectedStop = Math.Min(index, stops.Count - 2);
            Publish(BrushEditorOperations.RemoveStop(Brush!, index));
        }
    }

    private void OnReverseClick(object sender, RoutedEventArgs args)
    {
        if (BrushEditorOperations.Stops(Brush) != null)
        {
            Publish(BrushEditorOperations.Reverse(Brush!));
        }
    }

    private void OnStopStripSizeChanged(object sender, SizeChangedEventArgs args) => UpdateStopStrip();
    private void OnImagePreviewSizeChanged(object sender, SizeChangedEventArgs args)
    {
        var targetHeight = Math.Round(args.NewSize.Width * 9 / 16);
        if (targetHeight > 0 && BrushEditorPopupLayout.NeedsUpdate(ImagePreview.Height, targetHeight))
        {
            ImagePreview.Height = targetHeight;
        }
    }

    private bool IsStopHandleSource(object source)
    {
        for (var element = source as DependencyObject; element != null && element != StopStrip; element = VisualTreeHelper.GetParent(element))
        {
            if (element is Button)
            {
                return true;
            }
        }
        return false;
    }

    private void OnStopStripTapped(object sender, TappedRoutedEventArgs args)
    {
        if (IsStopHandleSource(args.OriginalSource) || StopStrip.ActualWidth <= 20
            || BrushEditorOperations.Stops(Brush) is not { Count: > 0 } stops)
        {
            return;
        }
        var offset = (args.GetPosition(StopStrip).X - 10) / (StopStrip.ActualWidth - 20);
        var index = Enumerable.Range(0, stops.Count).MinBy(index => Math.Abs(stops[index].Offset - offset));
        SelectStop(index);
        ((Button)StopHandles.Children[index]).Focus(FocusState.Pointer);
        args.Handled = true;
    }

    private void OnStopStripDoubleTapped(object sender, DoubleTappedRoutedEventArgs args)
    {
        if (IsStopHandleSource(args.OriginalSource))
        {
            return;
        }
        if (StopStrip.ActualWidth > 20)
        {
            AddStop((args.GetPosition(StopStrip).X - 10) / (StopStrip.ActualWidth - 20));
            args.Handled = true;
        }
    }

    private void UpdateStopStrip()
    {
        if (!_popupReady)
        {
            return;
        }
        var stops = BrushEditorOperations.Stops(Brush);
        var preview = new LinearGradientBrush { StartPoint = new(0, 0.5), EndPoint = new(1, 0.5) };
        foreach (var stop in stops ?? [])
        {
            preview.GradientStops.Add(new GradientStop { Color = stop.Color, Offset = stop.Offset });
        }
        StopTrack.Background = preview;
        // Keep the captured button alive while publishing replacement brushes during a drag.
        while (StopHandles.Children.Count > (stops?.Count ?? 0))
        {
            StopHandles.Children.RemoveAt(StopHandles.Children.Count - 1);
        }
        for (var index = 0; index < (stops?.Count ?? 0); index++)
        {
            if (index >= StopHandles.Children.Count)
            {
                var button = CreateHandle(OnStopPressed, OnStopMoved, OnStopReleased, OnStopCanceled, OnStopKeyDown);
                button.Click += OnStopClick;
                button.GotFocus += OnStopGotFocus;
                StopHandles.Children.Add(button);
            }
            var handle = (Button)StopHandles.Children[index];
            handle.Tag = index;
            PaintHandle(handle, stops![index].Color, index == _selectedStop);
            Canvas.SetLeft(handle, Math.Clamp(stops[index].Offset, 0, 1) * Math.Max(0, StopStrip.ActualWidth - 20) - 4);
            Canvas.SetTop(handle, 2);
            Windows.UI.Xaml.Automation.AutomationProperties.SetName(handle, $"色标 {index + 1}，位置 {stops[index].Offset:P1}");
            ToolTipService.SetToolTip(handle, $"{stops[index].Offset:P1}；Delete 删除；方向键移动");
        }
    }

    internal Button CreateHandle(
        PointerEventHandler pressed,
        PointerEventHandler moved,
        PointerEventHandler released,
        PointerEventHandler canceled,
        KeyEventHandler keyDown)
    {
        var handle = new Button
        {
            Width = 28,
            Height = 28,
            Style = (Style)Resources["BrushEditorHandleStyle"],
            IsTabStop = true,
            UseSystemFocusVisuals = true,
            ManipulationMode = ManipulationModes.None
        };
        // ButtonBase consumes pointer events and captures the pointer itself. Listen
        // to handled events so dragging works without replacing its accessible button behavior.
        handle.AddHandler(PointerPressedEvent, pressed, true);
        handle.AddHandler(PointerMovedEvent, moved, true);
        handle.AddHandler(PointerReleasedEvent, released, true);
        handle.AddHandler(PointerCanceledEvent, canceled, true);
        handle.AddHandler(PointerCaptureLostEvent, canceled, true);
        handle.AddHandler(KeyDownEvent, keyDown, true);
        return handle;
    }

    internal static bool IsPrimaryHandlePress(Button handle, PointerRoutedEventArgs args)
    {
        var point = args.GetCurrentPoint(handle);
        return args.Pointer.PointerDeviceType == PointerDeviceType.Mouse
            ? point.Properties.IsLeftButtonPressed : point.IsInContact;
    }

    internal static bool CaptureHandlePointer(Button handle, PointerRoutedEventArgs args) =>
        handle.PointerCaptures?.Any(pointer => pointer.PointerId == args.Pointer.PointerId) == true
        || handle.CapturePointer(args.Pointer);

    internal static void PaintHandle(Button handle, Color color, bool selected)
    {
        handle.Background = new SolidColorBrush(color);
        handle.BorderBrush = new SolidColorBrush(selected ? Color.FromArgb(255, 96, 205, 255) : Color.FromArgb(255, 128, 128, 128));
    }

    private void OnStopPressed(object sender, PointerRoutedEventArgs args)
    {
        if (_dragHandle == null && sender is Button { Tag: int index } handle && IsPrimaryHandlePress(handle, args))
        {
            SelectStop(index);
            handle.Focus(FocusState.Pointer);
            if (CaptureHandlePointer(handle, args))
            {
                _dragHandle = handle;
                _dragStop = index;
                _dragPointer = args.Pointer.PointerId;
                var offset = BrushEditorOperations.Stops(Brush)![index].Offset;
                _dragGrabOffset = args.GetCurrentPoint(StopStrip).Position.X - (10 + offset * (StopStrip.ActualWidth - 20));
            }
            args.Handled = true;
        }
    }

    private void OnStopMoved(object sender, PointerRoutedEventArgs args)
    {
        if (_dragHandle != null && args.Pointer.PointerId == _dragPointer && StopStrip.ActualWidth > 20)
        {
            var offset = (args.GetCurrentPoint(StopStrip).Position.X - _dragGrabOffset - 10) / (StopStrip.ActualWidth - 20);
            SetStopOffset(_dragStop, BrushEditorOperations.RoundDraggedOffset(offset));
            args.Handled = true;
        }
    }

    private void OnStopReleased(object sender, PointerRoutedEventArgs args)
    {
        if (ReferenceEquals(sender, _dragHandle) && args.Pointer.PointerId == _dragPointer)
        {
            CancelStripDrag();
            args.Handled = true;
        }
    }

    private void OnStopCanceled(object sender, PointerRoutedEventArgs args)
    {
        if (ReferenceEquals(sender, _dragHandle) && args.Pointer.PointerId == _dragPointer)
        {
            CancelStripDrag();
        }
    }

    private void OnStopClick(object sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: int index })
        {
            SelectStop(index);
        }
    }

    private void OnStopGotFocus(object sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: int index } && _selectedStop != index)
        {
            SelectStop(index);
        }
    }

    private void CancelStripDrag()
    {
        var handle = _dragHandle;
        _dragHandle = null;
        _dragStop = -1;
        handle?.ReleasePointerCaptures();
    }

    internal void HandleStopKey(int index, KeyRoutedEventArgs args)
    {
        if (args.Key == VirtualKey.Delete)
        {
            DeleteStop(index);
            args.Handled = true;
        }
        else if (BrushEditorOperations.Stops(Brush) is { } stops && index >= 0 && index < stops.Count)
        {
            var delta = args.Key is VirtualKey.Left or VirtualKey.Down ? -0.01 : args.Key is VirtualKey.Right or VirtualKey.Up ? 0.01 : 0;
            if (delta != 0)
            {
                SetStopOffset(index, stops[index].Offset + delta);
                args.Handled = true;
            }
        }
    }

    private void OnStopKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (sender is Button { Tag: int index })
        {
            SelectStop(index);
            HandleStopKey(index, args);
        }
    }

    private void ShowError(string message)
    {
        ErrorText.Text = $"无法更新笔刷：{message}";
        ErrorText.Margin = new Thickness(0, 8, 0, 0);
        ErrorText.Visibility = Visibility.Visible;
    }

    private void UpdateAdorner()
    {
        if (!_loaded || !IsEditorOpen || TargetElement == null || BrushEditorOperations.Stops(Brush) == null)
        {
            _adorner?.Hide();
            return;
        }
        _adorner ??= new BrushGradientAdorner(this);
        _adorner.Update();
    }
}
