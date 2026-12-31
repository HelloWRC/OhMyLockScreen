using System.Numerics;
using Windows.Devices.Input;
using Windows.Foundation;
using Windows.UI.Composition;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Hosting;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;

namespace OhMyLockScreen.Controls.Editor;

public sealed partial class InspectorHighlight : UserControl
{
    private const double Outset = 8;
    private readonly List<(UIElement Element, KeyFrameAnimation Animation)> _animations = [];
    private readonly PointerEventHandler _pointerMoved;
    private FrameworkElement? _target;
    private ScrollViewer? _scrollViewer;
    private CoreWindow? _window;
    private UIElement? _root;
    private Rect _bounds;
    private bool _isDismissing;

    public InspectorHighlight()
    {
        InitializeComponent();
        _pointerMoved = OnPointerMovedInWindow;
    }

    internal void Show(FrameworkElement target, ScrollViewer scrollViewer)
    {
        Clear();
        if (!IsLoaded || !target.IsLoaded || target.XamlRoot != XamlRoot) return;

        _target = target;
        _window = Window.Current.CoreWindow;
        _window.PointerPressed += OnWindowPointerPressed;
        // 专用编辑器的标签与输入框之间可能没有可命中的背景。
        _root = XamlRoot.Content;
        _root.AddHandler(PointerMovedEvent, _pointerMoved, true);
        target.Unloaded += OnUnloaded;
        target.LayoutUpdated += OnLayoutUpdated;
        _scrollViewer = scrollViewer;
        _scrollViewer.ViewChanged += OnViewChanged;
        UpdateBounds();
    }

    internal void Dismiss()
    {
        if (_target == null || _isDismissing) return;
        if (Marker.Visibility != Visibility.Visible)
        {
            Clear();
            return;
        }

        _isDismissing = true;
        DismissStoryboard.Begin();
    }

    private void OnDismissCompleted(object sender, object args)
    {
        if (_isDismissing) Clear();
    }

    internal void Clear()
    {
        if (_target == null) return;
        _root?.RemoveHandler(PointerMovedEvent, _pointerMoved);
        _root = null;
        _target.Unloaded -= OnUnloaded;
        _target.LayoutUpdated -= OnLayoutUpdated;
        _target = null;
        if (_window != null) _window.PointerPressed -= OnWindowPointerPressed;
        if (_scrollViewer != null) _scrollViewer.ViewChanged -= OnViewChanged;
        _window = null;
        _scrollViewer = null;
        Marker.Visibility = Visibility.Collapsed;
        if (_isDismissing)
        {
            _isDismissing = false;
            DismissStoryboard.Stop();
        }
        // XAML 可能到下一合成帧才完成停止，不能在这里立即关闭动画对象。
        foreach (var (element, animation) in _animations)
            element.StopAnimation(animation);
        _animations.Clear();
        _bounds = default;
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { IsLoaded: false } &&
            (ReferenceEquals(sender, this) || ReferenceEquals(sender, _target))) Clear();
    }

    private void OnPointerMovedInWindow(object sender, PointerRoutedEventArgs args)
    {
        // 滚动和重新布局也会让静止的鼠标进入属性行。
        if (args.IsGenerated || args.Pointer.PointerDeviceType != PointerDeviceType.Mouse || !IsLoaded) return;
        var point = args.GetCurrentPoint(this).Position;
        if (_bounds.Contains(point)) Dismiss();
    }

    private void OnWindowPointerPressed(CoreWindow sender, PointerEventArgs args)
    {
        if (_root == null || !IsLoaded) return;
        var point = args.CurrentPoint.Position;
        var local = _root.TransformToVisual(this).TransformPoint(point);
        if (!_bounds.Contains(local) ||
            VisualTreeHelper.GetOpenPopupsForXamlRoot(XamlRoot).Any(popup =>
                popup.Child is { } child && VisualTreeHelper.FindElementsInHostCoordinates(point, child).Any()))
        {
            Dismiss();
        }
    }

    private void OnLayoutUpdated(object? sender, object args) => UpdateBounds();

    private void OnViewChanged(object? sender, ScrollViewerViewChangedEventArgs args) => UpdateBounds();

    private void UpdateBounds()
    {
        if (_target is not { IsLoaded: true } target || _scrollViewer is not { IsLoaded: true } scroll ||
            !IsLoaded || target.XamlRoot != XamlRoot) return;
        for (DependencyObject? current = target; current != null && current != Parent;
             current = VisualTreeHelper.GetParent(current))
        {
            if (current is UIElement { Visibility: Visibility.Collapsed })
            {
                Clear();
                return;
            }
        }

        var viewport = scroll.TransformToVisual(this).TransformBounds(new Rect(0, 0, scroll.ActualWidth, scroll.ActualHeight));
        var bounds = target.TransformToVisual(this).TransformBounds(new Rect(0, 0, target.ActualWidth, target.ActualHeight));
        // 只截取属性本身的可见范围，外扩的边框和四角可以越过窗格边缘。
        bounds.Intersect(viewport);
        if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0)
        {
            _bounds = Rect.Empty;
            Marker.Visibility = Visibility.Collapsed;
            return;
        }
        if (_bounds == bounds) return;
        _bounds = bounds;
        Marker.Translation = new Vector3((float)(bounds.Left - Outset), (float)(bounds.Top - Outset), 0);
        Marker.Width = bounds.Width + 2 * Outset;
        Marker.Height = bounds.Height + 2 * Outset;
        Marker.Visibility = Visibility.Visible;
        if (_animations.Count != 0) return;
        Animate(Outline, Corners, false);
        Animate(PulseOutline, PulseCorners, true);
    }

    private void Animate(Grid outline, Grid corners, bool repeat)
    {
        var compositor = ElementCompositionPreview.GetElementVisual(this).Compositor;
        var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.16f, 1), new Vector2(0.3f, 1));
        var duration = TimeSpan.FromMilliseconds(repeat ? 1750 : 750);
        var arrival = repeat ? 750f / 1750 : 1f;

        if (!repeat) Fade(Tint, 0.05f);
        Fade(outline, 0.75f, repeat);
        Fade(corners, 1);

        // 逐边平移，只沿边长缩放，避免收拢时线宽和四角随属性行的长宽比变形。
        foreach (FrameworkElement part in outline.Children.Concat(corners.Children))
        {
            var x = part.HorizontalAlignment == HorizontalAlignment.Right ? 1 : -1;
            var y = part.VerticalAlignment == VerticalAlignment.Bottom ? 1 : -1;
            var direction = new Vector3(x, y, 0);
            if (part.HorizontalAlignment == HorizontalAlignment.Stretch)
            {
                Move(part, nameof(Scale), new Vector3(1 + 64 / (float)Marker.Width, 1, 1), Vector3.One);
            }
            else if (part.VerticalAlignment == VerticalAlignment.Stretch)
            {
                Move(part, nameof(Scale), new Vector3(1, 1 + 64 / (float)Marker.Height, 1), Vector3.One);
            }
            else
            {
                direction *= 2;
            }
            Move(part, nameof(Translation), direction * 32, Vector3.Zero);
        }

        void Start(UIElement element, string property, KeyFrameAnimation animation)
        {
            animation.Duration = duration;
            if (repeat)
            {
                animation.DelayTime = duration;
                animation.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
                animation.IterationBehavior = AnimationIterationBehavior.Forever;
            }
            // 通过 XAML 属性启动，避免首次显示时的布局提交覆盖底层 Visual 动画。
            animation.Target = property;
            element.StartAnimation(animation);
            _animations.Add((element, animation));
        }

        void Fade(UIElement element, float opacity, bool fadeOut = false)
        {
            var animation = compositor.CreateScalarKeyFrameAnimation();
            animation.InsertKeyFrame(0, 0);
            animation.InsertKeyFrame(arrival, opacity, ease);
            if (repeat) animation.InsertKeyFrame(1, fadeOut ? 0 : opacity, ease);
            Start(element, nameof(Opacity), animation);
        }

        void Move(UIElement element, string property, Vector3 from, Vector3 to)
        {
            var animation = compositor.CreateVector3KeyFrameAnimation();
            animation.InsertKeyFrame(0, from);
            animation.InsertKeyFrame(arrival, to, ease);
            if (repeat) animation.InsertKeyFrame(1, to);
            Start(element, property, animation);
        }
    }
}
