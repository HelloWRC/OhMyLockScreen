using System.Diagnostics;
using System.Globalization;
using Microsoft.UI.Xaml.Controls;
using OhMyLockScreen.Services.Scene;
using OhMyLockScreen.ViewModels;
using Windows.Foundation;
using Windows.Graphics.Display;
using Windows.System;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using PointerDeviceType = Windows.Devices.Input.PointerDeviceType;
using TreeViewItem = Microsoft.UI.Xaml.Controls.TreeViewItem;

namespace OhMyLockScreen;

public sealed partial class SceneEditorPage
{
    private const double ZoomCheckedTolerance = 0.0005;

    private readonly RectangleGeometry _sceneViewportClip = new();
    private readonly RectangleGeometry _canvasStageClip = new();
    private readonly HashSet<uint> _activeTouchPointers = [];
    private readonly EditorCanvasViewportTransition _viewportTransition = new();
    private Size _mainContentSize;
    private Rect _artboardRect;
    private Size? _lastAppliedLogicalSize;
    private DisplayInformation? _displayInformation;
    private bool _isPointerOverViewport;
    private bool _isSpacePanningKeyDown;
    private bool _isPanCursorApplied;
    private Point _lastPanPoint;
    private bool _viewportRendering;
    private long _viewportAnimationTimestamp;

    private void AttachViewportLifecycle()
    {
        SceneViewport.Clip = _sceneViewportClip;
        ViewModel.CanvasViewportChanged += OnCanvasViewportChanged;
        if (_window != null)
        {
            _window.CoreWindow.KeyUp += OnEditorKeyUp;
            _window.Activated += OnWindowActivated;
        }

        _displayInformation = DisplayInformation.GetForCurrentView();
        _displayInformation.DpiChanged += OnDisplayInformationDpiChanged;

        if (MainContent.ActualWidth > 0 && MainContent.ActualHeight > 0)
        {
            _mainContentSize = new Size(MainContent.ActualWidth, MainContent.ActualHeight);
        }

        if (SceneViewport.ActualWidth > 0 && SceneViewport.ActualHeight > 0)
        {
            ViewModel.SetViewportSize(new Size(SceneViewport.ActualWidth, SceneViewport.ActualHeight));
        }

        ViewModel.RefreshPrimaryScreenSize();
        ApplyCanvasViewport();
    }

    private void DetachViewportLifecycle()
    {
        StopViewportAnimation();
        _viewportTransition.Reset();
        ResetCanvasInteractionState();
        ViewModel.CanvasViewportChanged -= OnCanvasViewportChanged;
        if (_window != null)
        {
            _window.CoreWindow.KeyUp -= OnEditorKeyUp;
            _window.Activated -= OnWindowActivated;
        }

        if (_displayInformation != null)
        {
            _displayInformation.DpiChanged -= OnDisplayInformationDpiChanged;
            _displayInformation = null;
        }

        _lastAppliedLogicalSize = null;
        _artboardRect = default;
    }

    private void OnDisplayInformationDpiChanged(DisplayInformation sender, object args)
    {
        if (_loaded)
        {
            ViewModel.RefreshPrimaryScreenSize();
        }
    }

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == CoreWindowActivationState.Deactivated)
        {
            ResetCanvasInteractionState();
        }
    }

    private void OnSceneViewportSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (!_loaded)
        {
            return;
        }

        ViewModel.SetViewportSize(args.NewSize);
        ApplyCanvasViewport();
    }

    private void OnCanvasViewportChanged(object? sender, CanvasViewportChangedEventArgs args)
    {
        if (_loaded)
        {
            ApplyCanvasViewport(args.Animate);
        }
    }

    private void ApplyCanvasViewport(bool animate = false)
    {
        var viewportWidth = Math.Max(0, SceneViewport.ActualWidth);
        var viewportHeight = Math.Max(0, SceneViewport.ActualHeight);
        var viewportSize = new Size(viewportWidth, viewportHeight);
        _sceneViewportClip.Rect = new Rect(0, 0, viewportWidth, viewportHeight);

        bool logicalSizeChanged;
        if (ViewModel.IsFixedCanvasActive && ViewModel.LogicalCanvasSize is { Width: > 0, Height: > 0 } logical)
        {
            EditorPresenter.BackgroundViewportSize = default;
            CanvasStage.Width = logical.Width;
            CanvasStage.Height = logical.Height;
            _canvasStageClip.Rect = new Rect(0, 0, logical.Width, logical.Height);
            CanvasStage.Clip = _canvasStageClip;

            logicalSizeChanged = _lastAppliedLogicalSize != logical;
            _lastAppliedLogicalSize = logical;

            var targetZoom = ViewModel.EffectiveZoom;
            var targetPan = ViewModel.PanOffset;
            var shouldAnimate = animate
                && !logicalSizeChanged
                && viewportWidth > 0
                && viewportHeight > 0
                && _panelUiSettings.AnimationsEnabled
                && _viewportTransition.IsInitialized;

            if (shouldAnimate)
            {
                var now = Stopwatch.GetTimestamp();
                if (_viewportTransition.IsAnimating)
                {
                    AdvanceViewportTransition(now);
                }

                _viewportTransition.AnimateTo(targetZoom, targetPan);
                if (_viewportTransition.IsAnimating)
                {
                    StartViewportAnimation(now);
                }
                else
                {
                    StopViewportAnimation();
                }
            }
            else
            {
                StopViewportAnimation();
                _viewportTransition.SnapTo(targetZoom, targetPan);
            }

            RenderFixedCanvasStage(
                viewportSize,
                logical,
                _viewportTransition.CurrentZoom,
                _viewportTransition.CurrentPan,
                invalidateSelection: logicalSizeChanged);
            return;
        }

        StopViewportAnimation();
        _viewportTransition.Reset();
        EditorPresenter.BackgroundViewportSize = _mainContentSize;
        if (viewportWidth > 0 && viewportHeight > 0)
        {
            CanvasStage.Width = viewportWidth;
            CanvasStage.Height = viewportHeight;
        }
        else if (_mainContentSize is { Width: > 0, Height: > 0 })
        {
            CanvasStage.Width = _mainContentSize.Width;
            CanvasStage.Height = _mainContentSize.Height;
        }

        CanvasStage.Clip = null;
        CanvasStageTransform.ScaleX = 1;
        CanvasStageTransform.ScaleY = 1;
        CanvasStageTransform.TranslateX = 0;
        CanvasStageTransform.TranslateY = 0;
        _artboardRect = new Rect(0, 0, viewportWidth, viewportHeight);
        CanvasArtboardBorder.Visibility = Visibility.Collapsed;

        logicalSizeChanged = _lastAppliedLogicalSize != null;
        _lastAppliedLogicalSize = null;

        if (logicalSizeChanged)
        {
            InvalidateSelectionGeometry();
        }
        else if (!_selectionPending)
        {
            UpdateSelectionGeometry();
        }
    }

    private void RenderFixedCanvasStage(
        Size viewportSize,
        Size logicalCanvasSize,
        double zoom,
        Point pan,
        bool invalidateSelection)
    {
        var (tx, ty, artboardRect) = EditorCanvasViewport.ComputeStageTransform(
            viewportSize,
            logicalCanvasSize,
            zoom,
            pan);
        CanvasStageTransform.ScaleX = zoom;
        CanvasStageTransform.ScaleY = zoom;
        CanvasStageTransform.TranslateX = tx;
        CanvasStageTransform.TranslateY = ty;
        _artboardRect = artboardRect;

        if (artboardRect.Width > 0 && artboardRect.Height > 0)
        {
            Canvas.SetLeft(CanvasArtboardBorder, Math.Floor(artboardRect.X) - 1);
            Canvas.SetTop(CanvasArtboardBorder, Math.Floor(artboardRect.Y) - 1);
            CanvasArtboardBorder.Width = Math.Ceiling(artboardRect.Width) + 2;
            CanvasArtboardBorder.Height = Math.Ceiling(artboardRect.Height) + 2;
            CanvasArtboardBorder.Visibility = Visibility.Visible;
        }
        else
        {
            CanvasArtboardBorder.Visibility = Visibility.Collapsed;
        }

        if (invalidateSelection)
        {
            InvalidateSelectionGeometry();
        }
        else if (!_selectionPending)
        {
            UpdateSelectionGeometry();
        }
    }

    private void StartViewportAnimation(long timestamp)
    {
        _viewportAnimationTimestamp = timestamp;
        if (_viewportRendering)
        {
            return;
        }

        _viewportRendering = true;
        CompositionTarget.Rendering -= OnViewportAnimationRendering;
        CompositionTarget.Rendering += OnViewportAnimationRendering;
    }

    private void StopViewportAnimation()
    {
        _viewportAnimationTimestamp = 0;
        if (!_viewportRendering)
        {
            return;
        }

        _viewportRendering = false;
        CompositionTarget.Rendering -= OnViewportAnimationRendering;
    }

    private void AdvanceViewportTransition(long now)
    {
        if (!_viewportTransition.IsAnimating)
        {
            return;
        }

        var previous = _viewportAnimationTimestamp;
        _viewportAnimationTimestamp = now;
        var elapsedMs = previous > 0
            ? Math.Max(0, (now - previous) * 1000.0 / Stopwatch.Frequency)
            : 0;
        _viewportTransition.Advance(elapsedMs);
    }

    private void OnViewportAnimationRendering(object? sender, object args)
    {
        if (!_loaded
            || !ViewModel.IsFixedCanvasActive
            || ViewModel.LogicalCanvasSize is not { Width: > 0, Height: > 0 } logical)
        {
            StopViewportAnimation();
            return;
        }

        var now = Stopwatch.GetTimestamp();
        AdvanceViewportTransition(now);
        if (!_viewportTransition.IsAnimating)
        {
            StopViewportAnimation();
        }

        var viewportSize = new Size(Math.Max(0, SceneViewport.ActualWidth), Math.Max(0, SceneViewport.ActualHeight));
        RenderFixedCanvasStage(
            viewportSize,
            logical,
            _viewportTransition.CurrentZoom,
            _viewportTransition.CurrentPan,
            invalidateSelection: false);
    }

    private void OnResolutionFlyoutOpening(object sender, object args)
    {
        if (!_loaded)
        {
            return;
        }

        ViewModel.RefreshPrimaryScreenSize();
        ResolutionScreenMenuItem.Text = ViewModel.ScreenResolutionOptionLabel;
        ResolutionFitMenuItem.IsChecked = ViewModel.ResolutionMode == EditorCanvasResolutionMode.Fit;
        ResolutionScreenMenuItem.IsChecked = ViewModel.ResolutionMode == EditorCanvasResolutionMode.Screen;

        var selectedPresetId = ViewModel.ResolutionMode == EditorCanvasResolutionMode.Preset
            ? ViewModel.SelectedResolutionPreset?.Id
            : null;
        foreach (var item in ResolutionFlyout.Items.OfType<RadioMenuFlyoutItem>())
        {
            if (ReferenceEquals(item, ResolutionFitMenuItem) || ReferenceEquals(item, ResolutionScreenMenuItem))
            {
                continue;
            }

            item.IsChecked = selectedPresetId != null
                && string.Equals(item.Tag as string, selectedPresetId, StringComparison.OrdinalIgnoreCase);
        }
    }

    private void OnSelectFitResolutionClick(object sender, RoutedEventArgs args)
    {
        if (_loaded)
        {
            EndDrag();
            ClearHover();
            ViewModel.SelectFitResolution();
        }
    }

    private void OnSelectScreenResolutionClick(object sender, RoutedEventArgs args)
    {
        if (_loaded)
        {
            EndDrag();
            ClearHover();
            ViewModel.SelectScreenResolution();
        }
    }

    private void OnSelectResolutionPresetClick(object sender, RoutedEventArgs args)
    {
        if (_loaded && sender is FrameworkElement { Tag: string id })
        {
            EndDrag();
            ClearHover();
            ViewModel.SelectResolutionPresetById(id);
        }
    }

    private void OnZoomFlyoutOpening(object sender, object args)
    {
        if (!_loaded)
        {
            return;
        }

        ZoomAutoMenuItem.IsChecked = ViewModel.IsAutoZoom;
        var effectiveZoom = ViewModel.EffectiveZoom;
        foreach (var item in ZoomFlyout.Items.OfType<RadioMenuFlyoutItem>())
        {
            if (ReferenceEquals(item, ZoomAutoMenuItem))
            {
                continue;
            }

            item.IsChecked = !ViewModel.IsAutoZoom
                && TryParseZoomTag(item.Tag, out var presetZoom)
                && Math.Abs(effectiveZoom - presetZoom) < ZoomCheckedTolerance;
        }
    }

    private void OnSelectAutoZoomClick(object sender, RoutedEventArgs args)
    {
        if (_loaded)
        {
            ClearHover();
            ViewModel.SelectAutoZoom(animate: true);
        }
    }

    private void OnSelectZoomPresetClick(object sender, RoutedEventArgs args)
    {
        if (_loaded && sender is FrameworkElement { Tag: var tag } && TryParseZoomTag(tag, out var zoom))
        {
            ClearHover();
            ViewModel.SelectZoomPreset(zoom, animate: true);
        }
    }

    private static bool TryParseZoomTag(object? tag, out double zoom)
    {
        if (tag is double value && double.IsFinite(value))
        {
            zoom = value;
            return true;
        }

        if (tag is string text
            && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            && double.IsFinite(parsed))
        {
            zoom = parsed;
            return true;
        }

        zoom = 0;
        return false;
    }

    private void OnCanvasPointerEntered(object sender, PointerRoutedEventArgs args)
    {
        _isPointerOverViewport = true;
        UpdateCanvasCursor();
    }

    private bool TrackTouchPointerDown(PointerRoutedEventArgs args)
    {
        if (args.Pointer.PointerDeviceType != PointerDeviceType.Touch)
        {
            return false;
        }

        _activeTouchPointers.Add(args.Pointer.PointerId);
        if (_activeTouchPointers.Count < 2)
        {
            return false;
        }

        if (_dragPointer != null && _dragMode != CanvasDragMode.Pan)
        {
            EndDrag();
        }

        return true;
    }

    private void UntrackTouchPointer(PointerRoutedEventArgs args)
    {
        if (args.Pointer.PointerDeviceType == PointerDeviceType.Touch)
        {
            _activeTouchPointers.Remove(args.Pointer.PointerId);
        }
    }

    private void StartPanDrag(PointerRoutedEventArgs args, Point startPoint)
    {
        EndDrag();
        ClearHover();
        if (_viewportTransition.IsAnimating)
        {
            ApplyCanvasViewport(animate: false);
        }

        _dragPointer = args.Pointer.PointerId;
        _dragMode = CanvasDragMode.Pan;
        _lastPanPoint = startPoint;
        _dragStart = startPoint;
        if (!SceneViewport.CapturePointer(args.Pointer))
        {
            EndDrag();
            return;
        }

        args.Handled = true;
        UpdateCanvasCursor();
    }

    private void HandlePanPointerMoved(PointerRoutedEventArgs args)
    {
        var current = args.GetCurrentPoint(SceneViewport).Position;
        var deltaX = current.X - _lastPanPoint.X;
        var deltaY = current.Y - _lastPanPoint.Y;
        _lastPanPoint = current;
        if (deltaX != 0 || deltaY != 0)
        {
            ViewModel.PanBy(deltaX, deltaY);
        }

        args.Handled = true;
    }

    private void OnCanvasPointerWheelChanged(object sender, PointerRoutedEventArgs args)
    {
        if (!_loaded || !ViewModel.CanAdjustZoom)
        {
            return;
        }

        var point = args.GetCurrentPoint(SceneViewport);
        var delta = point.Properties.MouseWheelDelta;
        if (delta == 0)
        {
            return;
        }

        ClearHover();
        if (IsControlPressed(args))
        {
            if (_dragMode is not (CanvasDragMode.None or CanvasDragMode.Pan))
            {
                EndDrag();
            }

            var targetZoom = ViewModel.EffectiveZoom * Math.Pow(EditorCanvasViewport.WheelZoomBase, delta / 120.0);
            ViewModel.ZoomAtPoint(targetZoom, point.Position, animate: true);
            args.Handled = true;
            return;
        }

        if (point.Properties.IsHorizontalMouseWheel)
        {
            ViewModel.PanBy(-delta * EditorCanvasViewport.WheelPanMultiplier, 0, animate: true);
        }
        else if (IsShiftPressed(args))
        {
            ViewModel.PanBy(delta * EditorCanvasViewport.WheelPanMultiplier, 0, animate: true);
        }
        else
        {
            ViewModel.PanBy(0, delta * EditorCanvasViewport.WheelPanMultiplier, animate: true);
        }

        args.Handled = true;
    }

    private void OnCanvasManipulationStarted(object sender, ManipulationStartedRoutedEventArgs args)
    {
        if (_loaded && ViewModel.CanAdjustZoom
            && args.PointerDeviceType == PointerDeviceType.Touch
            && _activeTouchPointers.Count >= 2)
        {
            if (_dragMode is not (CanvasDragMode.None or CanvasDragMode.Pan))
            {
                EndDrag();
            }

            ClearHover();
            args.Handled = true;
        }
    }

    private void OnCanvasManipulationDelta(object sender, ManipulationDeltaRoutedEventArgs args)
    {
        if (!_loaded || !ViewModel.CanAdjustZoom || args.PointerDeviceType != PointerDeviceType.Touch)
        {
            return;
        }

        var hasScale = Math.Abs(args.Delta.Scale - 1.0) > 1e-4;
        if (_activeTouchPointers.Count < 2 && !hasScale)
        {
            return;
        }

        if (_dragMode is not (CanvasDragMode.None or CanvasDragMode.Pan))
        {
            EndDrag();
        }

        ClearHover();
        if (args.Delta.Translation.X != 0 || args.Delta.Translation.Y != 0)
        {
            ViewModel.PanBy(args.Delta.Translation.X, args.Delta.Translation.Y);
        }

        if (hasScale && double.IsFinite(args.Delta.Scale) && args.Delta.Scale > 0)
        {
            ViewModel.ZoomAtPoint(ViewModel.EffectiveZoom * args.Delta.Scale, args.Position);
        }

        args.Handled = true;
    }

    private void OnCanvasManipulationCompleted(object sender, ManipulationCompletedRoutedEventArgs args)
    {
        if (args.PointerDeviceType == PointerDeviceType.Touch)
        {
            _activeTouchPointers.Clear();
        }
    }

    private bool TryHandleViewportKeyDown(CoreWindow sender, KeyEventArgs args)
    {
        if (!ViewModel.CanAdjustZoom)
        {
            return false;
        }

        var control = (sender.GetKeyState(VirtualKey.Control) & CoreVirtualKeyStates.Down) != 0;
        var alt = (sender.GetKeyState(VirtualKey.Menu) & CoreVirtualKeyStates.Down) != 0;

        if (control && !alt && !HasOpenPopup())
        {
            switch (args.VirtualKey)
            {
                case VirtualKey.Number0:
                case VirtualKey.NumberPad0:
                    ClearHover();
                    ViewModel.ResetZoom(animate: true);
                    args.Handled = true;
                    return true;
                case (VirtualKey)187:
                case VirtualKey.Add:
                    ClearHover();
                    ViewModel.ZoomIn(animate: true);
                    args.Handled = true;
                    return true;
                case (VirtualKey)189:
                case VirtualKey.Subtract:
                    ClearHover();
                    ViewModel.ZoomOut(animate: true);
                    args.Handled = true;
                    return true;
            }
        }

        if (args.VirtualKey == VirtualKey.Space && !control && !alt && !HasOpenPopup() && !IsTextEditing())
        {
            if (!_isSpacePanningKeyDown && !CanActivateSpacePan())
            {
                return false;
            }

            _isSpacePanningKeyDown = true;
            UpdateCanvasCursor();
            args.Handled = true;
            return true;
        }

        return false;
    }

    private void OnEditorKeyUp(CoreWindow sender, KeyEventArgs args)
    {
        if (args.VirtualKey == VirtualKey.Space && _isSpacePanningKeyDown)
        {
            _isSpacePanningKeyDown = false;
            UpdateCanvasCursor();
        }
    }

    private bool CanActivateSpacePan()
    {
        if (_isPointerOverViewport)
        {
            return true;
        }

        return FocusManager.GetFocusedElement() is not (ButtonBase or ComboBox or SelectorItem or TreeViewItem or Slider or ToggleSwitch);
    }

    private void UpdateCanvasCursor()
    {
        if (_window?.CoreWindow is not { } coreWindow)
        {
            return;
        }

        var shouldUsePanCursor = _loaded
            && ViewModel.CanAdjustZoom
            && (_dragMode == CanvasDragMode.Pan
                || (_isSpacePanningKeyDown && _isPointerOverViewport && _dragMode == CanvasDragMode.None));
        if (shouldUsePanCursor == _isPanCursorApplied)
        {
            return;
        }

        _isPanCursorApplied = shouldUsePanCursor;
        coreWindow.PointerCursor = new CoreCursor(
            shouldUsePanCursor ? CoreCursorType.SizeAll : CoreCursorType.Arrow,
            0);
    }

    private void ResetCanvasInteractionState()
    {
        _isSpacePanningKeyDown = false;
        _isPointerOverViewport = false;
        _activeTouchPointers.Clear();
        if (_dragMode == CanvasDragMode.Pan)
        {
            EndDrag();
        }

        UpdateCanvasCursor();
    }
}
