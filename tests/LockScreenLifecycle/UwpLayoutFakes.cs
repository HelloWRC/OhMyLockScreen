// These declarations validate panel configuration.
// Measurement, arrangement and XAML parsing require the real UWP runtime.
namespace Windows.UI.Xaml
{
    public sealed class DataTemplate(Func<DependencyObject>? createContent = null)
    {
        public DependencyObject LoadContent() => createContent?.Invoke() ?? new FrameworkElement();
    }

    public enum GridUnitType
    {
        Auto,
        Pixel,
        Star
    }

    public readonly record struct GridLength(double Value, GridUnitType GridUnitType)
    {
        public static GridLength Auto => new(1, GridUnitType.Auto);
    }
}

namespace Windows.UI.Xaml.Controls
{
    // Panel realization is explicit test scaffolding. Item generation and data binding
    // remain the responsibility of the real ItemsControl runtime, not this harness.
    public class ItemsControl : Control
    {
        public static readonly DependencyProperty ItemsSourceProperty = DependencyProperty.Register(nameof(ItemsSource), typeof(object), typeof(ItemsControl), new PropertyMetadata(null));
        private ItemsPanelTemplate? _itemsPanel;
        public global::System.Collections.ObjectModel.ObservableCollection<object> Items { get; } = [];
        public object? ItemsSource
        {
            get; set;
        }
        public DataTemplate? ItemTemplate
        {
            get; set;
        }
        public Panel? ItemsPanelRoot
        {
            get; private set;
        }
        public bool DeferPanelCreation
        {
            get; set;
        }

        // Explicit hooks exercise the control's overrides without emulating UWP item generation.
        internal DependencyObject CreateItemContainer(object item) => IsItemItsOwnContainerOverride(item) ? (DependencyObject)item : GetContainerForItemOverride();
        internal void PrepareItemContainer(DependencyObject element, object item) => PrepareContainerForItemOverride(element, item);
        internal void ClearItemContainer(DependencyObject element, object item) => ClearContainerForItemOverride(element, item);
        internal void SimulateStaleItemContainerClear(DependencyObject element, object item)
            => ClearContainerForItemOverride(element, item);
        protected virtual DependencyObject GetContainerForItemOverride() => new ContentPresenter();
        protected virtual bool IsItemItsOwnContainerOverride(object item) => item is UIElement;
        protected virtual void PrepareContainerForItemOverride(DependencyObject element, object item)
        {
            if (element is ContentPresenter presenter && !ReferenceEquals(element, item))
            {
                presenter.Content = item;
            }
        }

        protected virtual void ClearContainerForItemOverride(DependencyObject element, object item)
        {
            if (element is ContentPresenter presenter && !ReferenceEquals(element, item))
            {
                presenter.Content = null;
            }
        }

        public ItemsPanelTemplate? ItemsPanel
        {
            get => _itemsPanel;
            set
            {
                _itemsPanel = value;
                if (!DeferPanelCreation)
                {
                    RealizeItemsPanel();
                }
            }
        }

        public void RealizeItemsPanel()
        {
            ItemsPanelRoot = _itemsPanel?.CreatePanel();
            RaiseLayoutUpdated();
        }
    }

    public sealed class ItemsPanelTemplate(Func<Panel> createPanel)
    {
        internal Panel CreatePanel() => createPanel();
    }

    public enum Orientation
    {
        Vertical,
        Horizontal
    }

    public class Panel : FrameworkElement
    {
        public Media.Brush? Background { get; set; }
        public Panel()
        {
            Children = new UIElementCollection(this);
        }

        public UIElementCollection Children { get; }
    }

    public sealed class UIElementCollection(Panel owner) : global::System.Collections.ObjectModel.Collection<UIElement>
    {
        protected override void InsertItem(int index, UIElement item)
        {
            DependencyObject.AttachSingleParentChild(owner, null, item);
            base.InsertItem(index, item);
        }

        protected override void SetItem(int index, UIElement item)
        {
            var previous = this[index];
            DependencyObject.AttachSingleParentChild(owner, previous, item);
            base.SetItem(index, item);
        }

        protected override void RemoveItem(int index)
        {
            var previous = this[index];
            base.RemoveItem(index);
            DependencyObject.AttachSingleParentChild(owner, previous, null);
        }

        protected override void ClearItems()
        {
            var previous = Items.ToArray();
            base.ClearItems();
            foreach (var item in previous)
            {
                DependencyObject.AttachSingleParentChild(owner, item, null);
            }
        }
    }
    public class Canvas : Panel
    {
        public static void SetLeft(UIElement element, double value) { }
        public static void SetTop(UIElement element, double value) { }
        public static double GetLeft(UIElement element) => double.NaN;
        public static double GetTop(UIElement element) => double.NaN;
    }
    public sealed class StackPanel : Panel
    {
        public Orientation Orientation
        {
            get; set;
        }
        public double Spacing
        {
            get; set;
        }
    }

    public class Grid : Panel
    {
        public static readonly DependencyProperty RowProperty = RegisterPosition("Row", 0);
        public static readonly DependencyProperty ColumnProperty = RegisterPosition("Column", 0);
        public static readonly DependencyProperty RowSpanProperty = RegisterPosition("RowSpan", 1);
        public static readonly DependencyProperty ColumnSpanProperty = RegisterPosition("ColumnSpan", 1);
        public static void SetColumn(DependencyObject target, int column) => target.SetValue(ColumnProperty, column);
        private static DependencyProperty RegisterPosition(string name, int minimum)
        {
            return DependencyProperty.RegisterAttached(name, typeof(int), typeof(Grid), new PropertyMetadata(minimum, (_, args) =>
            {
                if ((int)args.NewValue! < minimum)
                {
                    throw new ArgumentException($"{name} must be at least {minimum}.");
                }
            }));
        }

        public List<RowDefinition> RowDefinitions { get; } = [];
        public List<ColumnDefinition> ColumnDefinitions { get; } = [];
        public double RowSpacing
        {
            get; set;
        }
        public double ColumnSpacing
        {
            get; set;
        }
    }

    public sealed class RowDefinition
    {
        public double ActualHeight { get; set; }
        public GridLength Height { get; set; } = new(1, GridUnitType.Star);
        public double MinHeight
        {
            get; set;
        }
        public double MaxHeight { get; set; } = double.PositiveInfinity;
    }

    public sealed class ColumnDefinition
    {
        public double ActualWidth { get; set; }
        public GridLength Width { get; set; } = new(1, GridUnitType.Star);
        public double MinWidth
        {
            get; set;
        }
        public double MaxWidth { get; set; } = double.PositiveInfinity;
    }
}

namespace CommunityToolkit.WinUI
{
    using Windows.UI.Xaml;
    using Windows.UI.Xaml.Media;

    public static class DependencyObjectExtensions
    {
        public static T? FindAscendant<T>(this DependencyObject element) where T : DependencyObject
        {
            while (VisualTreeHelper.GetParent(element) is { } parent)
            {
                if (parent is T match)
                {
                    return match;
                }

                element = parent;
            }

            return null;
        }
    }
}

namespace CommunityToolkit.WinUI.Controls
{
    public sealed class WrapPanel : Windows.UI.Xaml.Controls.Panel
    {
        public Windows.UI.Xaml.Controls.Orientation Orientation
        {
            get; set;
        }
        public double HorizontalSpacing
        {
            get; set;
        }
        public double VerticalSpacing
        {
            get; set;
        }
    }
}

namespace OhMyLockScreen.Shared.Controls.Scene
{
    public sealed partial class ComponentPresenter
    {
        internal void LoadDecoratorRoot(Windows.UI.Xaml.FrameworkElement root) => OnDecoratorLoading(root, EventArgs.Empty);

        private static bool IsContentCollapsed(global::OhMyLockScreen.Shared.Abstractions.Controls.Scene.ComponentBase component)
            => component.Visibility == Windows.UI.Xaml.Visibility.Collapsed;
        private static IDisposable? ShowCollapsedContentInEditor(global::OhMyLockScreen.Shared.Abstractions.Controls.Scene.ComponentBase component, Action publish) => null;

        // Native content templating and rendering are verified by the UWP preview.
        private void InitializeComponent()
        {
        }
    }

    public sealed partial class LayoutControl
    {
        private void InitializeComponent()
        {
            Resources["ComponentContainerTemplate"] = new Windows.UI.Xaml.DataTemplate(() => new ComponentPresenter());
            Resources["CanvasItemsPanel"] = new Windows.UI.Xaml.Controls.ItemsPanelTemplate(() => new AutoSizedCanvas());
            Resources["StackPanelItemsPanel"] = new Windows.UI.Xaml.Controls.ItemsPanelTemplate(() => new Windows.UI.Xaml.Controls.StackPanel());
            Resources["WrapPanelItemsPanel"] = new Windows.UI.Xaml.Controls.ItemsPanelTemplate(() => new CommunityToolkit.WinUI.Controls.WrapPanel());
            Resources["GridItemsPanel"] = new Windows.UI.Xaml.Controls.ItemsPanelTemplate(() => new AutoSizedGrid());
        }
    }

    public sealed class AutoSizedCanvas : Windows.UI.Xaml.Controls.Canvas;
    public sealed class AutoSizedGrid : Windows.UI.Xaml.Controls.Grid;

    internal sealed class TestCompiledBindings(Action update)
    {
        internal void Update() => update();

        internal void StopTracking()
        {
        }
    }

    public sealed partial class ScenePresenter
    {
        private readonly global::OhMyLockScreen.Shared.Controls.UI.ChainedDecorator DecoratorHost = new();
        private readonly Windows.UI.Xaml.Controls.Grid SceneRoot = new();
        private readonly Windows.UI.Xaml.Controls.Grid BackgroundViewport = new();
        private readonly Windows.UI.Xaml.Controls.Grid BackgroundParallaxHost = new();
        private readonly Windows.UI.Xaml.Controls.Grid BackgroundLayer = new();
        private readonly global::OhMyLockScreen.VideoSurface.VideoSurface BackgroundVideo = new();
        private readonly Windows.UI.Xaml.Controls.Border SystemBackgroundImageElement = new();
        private readonly Windows.UI.Xaml.Media.ImageBrush SystemBackgroundImageBrush = new()
        {
            Stretch = Windows.UI.Xaml.Media.Stretch.UniformToFill,
            AlignmentX = Windows.UI.Xaml.Media.AlignmentX.Center,
            AlignmentY = Windows.UI.Xaml.Media.AlignmentY.Center
        };
        private readonly Windows.UI.Xaml.Controls.Border WallpaperImage = new();
        private readonly Windows.UI.Xaml.Media.ImageBrush WallpaperImageBrush = new()
        {
            Stretch = Windows.UI.Xaml.Media.Stretch.UniformToFill,
            AlignmentX = Windows.UI.Xaml.Media.AlignmentX.Center,
            AlignmentY = Windows.UI.Xaml.Media.AlignmentY.Center
        };
        private readonly Windows.UI.Xaml.Controls.Grid LayersLayer = new();
        private readonly Windows.UI.Xaml.Media.TranslateTransform LayersTransform = new();
        private new readonly TestCompiledBindings Bindings = new(() =>
        {
        });

        internal global::OhMyLockScreen.Shared.Controls.UI.ChainedDecorator DecoratorHostElement => DecoratorHost;
        internal Windows.UI.Xaml.Controls.Grid BackgroundLayerElement => BackgroundLayer;
        internal Windows.UI.Xaml.Controls.Grid BackgroundViewportElement => BackgroundViewport;
        internal Windows.UI.Xaml.Controls.Grid SceneRootElement => SceneRoot;
        internal Windows.UI.Xaml.Controls.Grid BackgroundParallaxHostElement => BackgroundParallaxHost;
        internal Windows.UI.Xaml.Controls.Border SystemBackgroundElement => SystemBackgroundImageElement;
        internal Windows.UI.Xaml.Media.ImageBrush SystemBackgroundBrush => SystemBackgroundImageBrush;
        internal Windows.UI.Xaml.Controls.Border WallpaperElement => WallpaperImage;
        internal Windows.UI.Xaml.Media.ImageBrush WallpaperBrush => WallpaperImageBrush;
        internal Task RefreshSystemBackgroundForTestAsync() => RefreshSystemBackgroundAsync();
        internal Windows.UI.Xaml.Controls.Grid LayersLayerElement => LayersLayer;
        internal Windows.UI.Xaml.Media.TranslateTransform LayersTranslation => LayersTransform;

        private void InitializeComponent()
        {
            SystemBackgroundImageElement.Background = SystemBackgroundImageBrush;
            WallpaperImage.Background = WallpaperImageBrush;
            BackgroundParallaxHost.Children.Add(SystemBackgroundImageElement);
            BackgroundParallaxHost.Children.Add(WallpaperImage);
            BackgroundParallaxHost.Children.Add(BackgroundLayer);
            BackgroundVideo.Dispatcher = Dispatcher;
            BackgroundLayer.Children.Add(BackgroundVideo);
            BackgroundViewport.Children.Add(BackgroundParallaxHost);
            BackgroundViewport.SizeChanged += (_, _) =>
                BackgroundParallaxHost.Resize(BackgroundViewport.ActualWidth, BackgroundViewport.ActualHeight);
            SceneRoot.Children.Add(BackgroundViewport);
            SceneRoot.Children.Add(LayersLayer);
            DecoratorHost.SetTemplatePart("PART_Host", new Windows.UI.Xaml.Controls.Border());
            DecoratorHost.ApplyTemplateForTest();
            DecoratorHost.Child = SceneRoot;
            DecoratorHost.Chain = Decorators;
            Content = DecoratorHost;
        }
    }
}

namespace OhMyLockScreen.Shared.Controls.UI
{
    public sealed class ShadowDecorator : Windows.UI.Xaml.Controls.ContentControl, IVisualOutsetProvider
    {
        public static readonly Windows.UI.Xaml.DependencyProperty ShadowSpecProperty = Windows.UI.Xaml.DependencyProperty.Register(
            nameof(ShadowSpec), typeof(ShadowEffectSpec), typeof(ShadowDecorator), new Windows.UI.Xaml.PropertyMetadata(null));

        public static readonly Windows.UI.Xaml.DependencyProperty SourceElementProperty = Windows.UI.Xaml.DependencyProperty.Register(
            nameof(SourceElement), typeof(Windows.UI.Xaml.FrameworkElement), typeof(ShadowDecorator), new Windows.UI.Xaml.PropertyMetadata(null));

        public ShadowEffectSpec? ShadowSpec
        {
            get => (ShadowEffectSpec?)GetValue(ShadowSpecProperty);
            set => SetValue(ShadowSpecProperty, value);
        }

        public Windows.UI.Xaml.FrameworkElement? SourceElement
        {
            get => (Windows.UI.Xaml.FrameworkElement?)GetValue(SourceElementProperty);
            set => SetValue(SourceElementProperty, value);
        }

        public double VisualOutset => 0;

        public event EventHandler? VisualOutsetChanged;

        internal void NotifyVisualOutsetChanged() => VisualOutsetChanged?.Invoke(this, EventArgs.Empty);
    }

    public sealed class OpacityDecorator : Windows.UI.Xaml.Controls.ContentControl, IVisualOutsetProvider
    {
        public static readonly Windows.UI.Xaml.DependencyProperty OpacitySpecProperty = Windows.UI.Xaml.DependencyProperty.Register(
            nameof(OpacitySpec), typeof(OpacityEffectSpec), typeof(OpacityDecorator), new Windows.UI.Xaml.PropertyMetadata(null));

        public static readonly Windows.UI.Xaml.DependencyProperty SourceElementProperty = Windows.UI.Xaml.DependencyProperty.Register(
            nameof(SourceElement), typeof(Windows.UI.Xaml.FrameworkElement), typeof(OpacityDecorator), new Windows.UI.Xaml.PropertyMetadata(null));

        public OpacityEffectSpec? OpacitySpec
        {
            get => (OpacityEffectSpec?)GetValue(OpacitySpecProperty);
            set => SetValue(OpacitySpecProperty, value);
        }

        public Windows.UI.Xaml.FrameworkElement? SourceElement
        {
            get => (Windows.UI.Xaml.FrameworkElement?)GetValue(SourceElementProperty);
            set => SetValue(SourceElementProperty, value);
        }

        public double VisualOutset => 0;

        public Windows.UI.Xaml.Thickness VisualOutsetThickness => default;

        public event EventHandler? VisualOutsetChanged;

        internal void NotifyVisualOutsetChanged() => VisualOutsetChanged?.Invoke(this, EventArgs.Empty);
    }

    public sealed class StrokeDecorator : Windows.UI.Xaml.Controls.ContentControl, IVisualOutsetProvider
    {
        public static readonly Windows.UI.Xaml.DependencyProperty StrokeSpecProperty = Windows.UI.Xaml.DependencyProperty.Register(
            nameof(StrokeSpec), typeof(StrokeEffectSpec), typeof(StrokeDecorator), new Windows.UI.Xaml.PropertyMetadata(null));

        public static readonly Windows.UI.Xaml.DependencyProperty SourceElementProperty = Windows.UI.Xaml.DependencyProperty.Register(
            nameof(SourceElement), typeof(Windows.UI.Xaml.FrameworkElement), typeof(StrokeDecorator), new Windows.UI.Xaml.PropertyMetadata(null));

        public StrokeEffectSpec? StrokeSpec
        {
            get => (StrokeEffectSpec?)GetValue(StrokeSpecProperty);
            set => SetValue(StrokeSpecProperty, value);
        }

        public Windows.UI.Xaml.FrameworkElement? SourceElement
        {
            get => (Windows.UI.Xaml.FrameworkElement?)GetValue(SourceElementProperty);
            set => SetValue(SourceElementProperty, value);
        }

        public double VisualOutset => StrokeMorphologyPlanner.GetVisualOutset(StrokeSpec);

        public event EventHandler? VisualOutsetChanged;

        internal void NotifyVisualOutsetChanged() => VisualOutsetChanged?.Invoke(this, EventArgs.Empty);
    }

    public sealed class StripeMaskDecorator : Windows.UI.Xaml.Controls.ContentControl, IVisualRedirectSourceProvider
    {
        public static readonly Windows.UI.Xaml.DependencyProperty IsMaskActiveProperty = Windows.UI.Xaml.DependencyProperty.Register(
            nameof(IsMaskActive), typeof(bool), typeof(StripeMaskDecorator), new Windows.UI.Xaml.PropertyMetadata(false));

        public bool IsMaskActive
        {
            get => GetValue(IsMaskActiveProperty) is true;
            set => SetValue(IsMaskActiveProperty, value);
        }

        public Windows.UI.Xaml.FrameworkElement? VisualRedirectSource { get; set; }

        public event EventHandler? VisualRedirectSourceChanged;

        internal void NotifyRedirectSourceChanged() => VisualRedirectSourceChanged?.Invoke(this, EventArgs.Empty);
    }
}
