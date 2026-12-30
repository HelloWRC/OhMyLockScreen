namespace OhMyLockScreen.Shared.Controls.UI
{
    // These portable controls have no XAML apartment. RenderingPreview exercises the real shutdown hooks.
    internal static class SecondaryViewShutdown
    {
        internal static bool TryAttach(FeatureHost.FeatureAttacher attacher) => true;
        internal static void Detach(FeatureHost.FeatureAttacher attacher) { }
    }
}

namespace Windows.UI.Xaml.Media
{
    public static class CompositionTarget
    {
        public static event EventHandler<object>? Rendering;
        internal static void RenderFrame() => Rendering?.Invoke(null, EventArgs.Empty);
        internal static bool HasSubscribers => Rendering != null;
    }
}

// Minimal dependency-property and binding declarations for framework tests.
// These capture binding contracts; they do not emulate the UWP binding engine.
namespace Windows.UI.Xaml
{
    public delegate void PropertyChangedCallback(DependencyObject sender, DependencyPropertyChangedEventArgs args);
    public delegate void DependencyPropertyChangedCallback(DependencyObject sender, DependencyProperty property);
    public sealed class DependencyPropertyChangedEventArgs(object? oldValue, object? newValue)
    {
        public object? OldValue { get; } = oldValue;
        public object? NewValue { get; } = newValue;
    }

    public sealed class PropertyMetadata(object? defaultValue, PropertyChangedCallback? callback = null)
    {
        internal object? DefaultValue { get; } = defaultValue;
        internal PropertyChangedCallback? Callback { get; } = callback;
    }

    public sealed class DependencyProperty
    {
        public static object UnsetValue { get; } = new();
        internal PropertyMetadata Metadata
        {
            get;
        }

        private readonly Type? _owner;

        private DependencyProperty(PropertyMetadata metadata, Type? owner)
        {
            Metadata = metadata;
            _owner = owner;
        }

        public static DependencyProperty Register(string name, Type type, Type owner, PropertyMetadata metadata) => new(metadata, owner);
        public static DependencyProperty RegisterAttached(string name, Type type, Type owner, PropertyMetadata metadata) => new(metadata, null);

        internal void ValidateOwner(DependencyObject target)
        {
            if (_owner != null && !_owner.IsInstanceOfType(target))
            {
                throw new global::System.Runtime.InteropServices.COMException("The dependency property does not belong to this target.");
            }
        }
    }

    public class DependencyObject
    {
        public DependencyObject? VisualParent { get; set; }
        private readonly Dictionary<DependencyProperty, object?> _values = [];
        private readonly Dictionary<long, (DependencyProperty Property, DependencyPropertyChangedCallback Callback)> _callbacks = [];
        private long _nextCallbackToken;

        public long RegisterPropertyChangedCallback(DependencyProperty property, DependencyPropertyChangedCallback callback)
        {
            var token = ++_nextCallbackToken;
            _callbacks.Add(token, (property, callback));
            return token;
        }

        public void UnregisterPropertyChangedCallback(DependencyProperty property, long token) => _callbacks.Remove(token);

        private void NotifyPropertyChanged(DependencyProperty property)
        {
            foreach (var entry in _callbacks.Values.ToArray())
            {
                if (ReferenceEquals(entry.Property, property))
                {
                    entry.Callback(this, property);
                }
            }
        }
        public object? GetValue(DependencyProperty property)
        {
            property.ValidateOwner(this);
            return _values.TryGetValue(property, out var value) ? value : property.Metadata.DefaultValue;
        }
        public void SetValue(DependencyProperty property, object? value)
        {
            var previous = GetValue(property);
            if (this is FrameworkElement element)
            {
                element.Bindings.Remove(property);
            }

            var hadPrevious = _values.TryGetValue(property, out var storedPrevious);
            _values[property] = value;
            if (Equals(previous, value))
            {
                return;
            }

            try
            {
                property.Metadata.Callback?.Invoke(this, new DependencyPropertyChangedEventArgs(previous, value));
            }
            catch
            {
                if (hadPrevious)
                {
                    _values[property] = storedPrevious;
                }
                else
                {
                    _values.Remove(property);
                }

                throw;
            }

            NotifyPropertyChanged(property);
        }

        internal static void AttachSingleParentChild(DependencyObject parent, object? previous, object? next)
        {
            if (next is DependencyObject newChild
                && newChild.VisualParent != null
                && !ReferenceEquals(newChild.VisualParent, parent))
            {
                throw new ArgumentException("Element is already the child of another element.");
            }

            if (previous is DependencyObject oldChild && ReferenceEquals(oldChild.VisualParent, parent))
            {
                oldChild.VisualParent = null;
            }

            if (next is DependencyObject attachedChild)
            {
                attachedChild.VisualParent = parent;
            }
        }

        public object? ReadLocalValue(DependencyProperty property)
        {
            property.ValidateOwner(this);
            return _values.TryGetValue(property, out var value) ? value : DependencyProperty.UnsetValue;
        }

        public void ClearValue(DependencyProperty property)
        {
            var previous = GetValue(property);
            _values.Remove(property);
            if (this is FrameworkElement element)
            {
                element.Bindings.Remove(property);
            }

            var current = GetValue(property);
            if (!Equals(previous, current))
            {
                property.Metadata.Callback?.Invoke(this, new DependencyPropertyChangedEventArgs(previous, current));
                NotifyPropertyChanged(property);
            }
        }
    }

    public sealed class PropertyPath(string path)
    {
        public string Path { get; } = path;
    }

    public partial class UIElement : DependencyObject
    {
        public static readonly DependencyProperty Transform3DProperty = DependencyProperty.Register(
            nameof(Transform3D), typeof(Media.Media3D.Transform3D), typeof(UIElement), new PropertyMetadata(null));

        public Media.Media3D.Transform3D? Transform3D
        {
            get => (Media.Media3D.Transform3D?)GetValue(Transform3DProperty);
            set => SetValue(Transform3DProperty, value);
        }

        public static readonly DependencyProperty IsHitTestVisibleProperty = DependencyProperty.Register(
            nameof(IsHitTestVisible), typeof(bool), typeof(UIElement), new PropertyMetadata(true));

        public bool IsHitTestVisible
        {
            get => (bool)GetValue(IsHitTestVisibleProperty)!;
            set => SetValue(IsHitTestVisibleProperty, value);
        }

        public Media.GeneralTransform TransformToVisual(UIElement visual) => new();
        public Media.RectangleGeometry? Clip { get; set; }
        public void UpdateLayout()
        {
        }

        public static readonly DependencyProperty OpacityProperty = DependencyProperty.Register(
            nameof(Opacity),
            typeof(double),
            typeof(UIElement),
            new PropertyMetadata(1.0));
        public static readonly DependencyProperty VisibilityProperty = DependencyProperty.Register(
            nameof(Visibility),
            typeof(Visibility),
            typeof(UIElement),
            new PropertyMetadata(Visibility.Visible));
        public static readonly DependencyProperty RenderTransformProperty = DependencyProperty.Register(
            nameof(RenderTransform),
            typeof(Media.Transform),
            typeof(UIElement),
            new PropertyMetadata(null));
        public static readonly DependencyProperty RenderTransformOriginProperty = DependencyProperty.Register(
            nameof(RenderTransformOrigin),
            typeof(Windows.Foundation.Point),
            typeof(UIElement),
            new PropertyMetadata(default(Windows.Foundation.Point)));

        public double Opacity
        {
            get => (double)GetValue(OpacityProperty)!;
            set => SetValue(OpacityProperty, value);
        }

        public Visibility Visibility
        {
            get => (Visibility)GetValue(VisibilityProperty)!;
            set => SetValue(VisibilityProperty, value);
        }

        public Media.Transform? RenderTransform
        {
            get => (Media.Transform?)GetValue(RenderTransformProperty);
            set => SetValue(RenderTransformProperty, value);
        }

        public Windows.Foundation.Point RenderTransformOrigin
        {
            get => (Windows.Foundation.Point)GetValue(RenderTransformOriginProperty)!;
            set => SetValue(RenderTransformOriginProperty, value);
        }
    }
    public enum HorizontalAlignment
    {
        Left,
        Center,
        Right,
        Stretch
    }

    public enum VerticalAlignment
    {
        Top,
        Center,
        Bottom,
        Stretch
    }

    public readonly record struct Thickness(double Left, double Top, double Right, double Bottom)
    {
        public Thickness(double uniform) : this(uniform, uniform, uniform, uniform) { }
    }

    public readonly record struct CornerRadius(double TopLeft, double TopRight, double BottomRight, double BottomLeft)
    {
        public CornerRadius(double uniform) : this(uniform, uniform, uniform, uniform) { }
    }
    public sealed class Style
    {
        public Type? TargetType { get; set; }
    }

    public class FrameworkElement : UIElement
    {
        public static readonly DependencyProperty StyleProperty = DependencyProperty.Register(
            nameof(Style), typeof(Style), typeof(FrameworkElement), new PropertyMetadata(null));
        public Style? Style
        {
            get => (Style?)GetValue(StyleProperty);
            set => SetValue(StyleProperty, value);
        }
        public XamlRoot? XamlRoot { get; set; }
        public ElementTheme ActualTheme { get; set; }
        public static readonly DependencyProperty RequestedThemeProperty = DependencyProperty.Register(
            nameof(RequestedTheme), typeof(ElementTheme), typeof(FrameworkElement), new PropertyMetadata(ElementTheme.Default));
        public ElementTheme RequestedTheme
        {
            get => (ElementTheme)GetValue(RequestedThemeProperty)!;
            set => SetValue(RequestedThemeProperty, value);
        }
        public double MaxWidth { get; set; }
        public event Action<FrameworkElement, object>? ActualThemeChanged;
        public void ChangeTheme(ElementTheme theme)
        {
            ActualTheme = theme;
            ActualThemeChanged?.Invoke(this, EventArgs.Empty);
        }
        public double ActualWidth
        {
            get;
            set;
        }

        public double ActualHeight
        {
            get;
            set;
        }

        public static readonly DependencyProperty WidthProperty = DependencyProperty.Register(nameof(Width), typeof(double), typeof(FrameworkElement), new PropertyMetadata(double.NaN));
        public static readonly DependencyProperty HeightProperty = DependencyProperty.Register(nameof(Height), typeof(double), typeof(FrameworkElement), new PropertyMetadata(double.NaN));
        public static readonly DependencyProperty HorizontalAlignmentProperty = DependencyProperty.Register(nameof(HorizontalAlignment), typeof(HorizontalAlignment), typeof(FrameworkElement), new PropertyMetadata(HorizontalAlignment.Stretch));
        public static readonly DependencyProperty VerticalAlignmentProperty = DependencyProperty.Register(nameof(VerticalAlignment), typeof(VerticalAlignment), typeof(FrameworkElement), new PropertyMetadata(VerticalAlignment.Stretch));
        public static readonly DependencyProperty MarginProperty = DependencyProperty.Register(nameof(Margin), typeof(Thickness), typeof(FrameworkElement), new PropertyMetadata(default(Thickness)));
        public double Width
        {
            get => (double)GetValue(WidthProperty)!; set => SetValue(WidthProperty, value);
        }
        public double Height
        {
            get => (double)GetValue(HeightProperty)!; set => SetValue(HeightProperty, value);
        }
        public HorizontalAlignment HorizontalAlignment
        {
            get => (HorizontalAlignment)GetValue(HorizontalAlignmentProperty)!; set => SetValue(HorizontalAlignmentProperty, value);
        }
        public VerticalAlignment VerticalAlignment
        {
            get => (VerticalAlignment)GetValue(VerticalAlignmentProperty)!; set => SetValue(VerticalAlignmentProperty, value);
        }
        public Thickness Margin
        {
            get => (Thickness)GetValue(MarginProperty)!; set => SetValue(MarginProperty, value);
        }
        public object? DataContext
        {
            get; set;
        }
        public Dictionary<object, object> Resources { get; } = [];
        private Core.CoreDispatcher? _dispatcher = new(Window.Current);
        public Core.CoreDispatcher Dispatcher
        {
            get => _dispatcher!;
            internal set => _dispatcher = value;
        }

        public event UwpTypedEventHandler<FrameworkElement, object>? Loading;
        public event UwpEventHandler<RoutedEventArgs>? Loaded;
        public event UwpEventHandler<RoutedEventArgs>? Unloaded;
        public event UwpEventHandler<SizeChangedEventArgs>? SizeChanged;
        public void Resize(double width, double height)
        {
            ActualWidth = width;
            ActualHeight = height;
            SizeChanged?.Invoke(this, new SizeChangedEventArgs());
        }
        public event UwpEventHandler<object>? LayoutUpdated;
        public Dictionary<DependencyProperty, Data.Binding> Bindings { get; } = [];

        public void SetBinding(DependencyProperty property, Data.Binding binding) => Bindings[property] = binding;
        public Data.BindingExpression? GetBindingExpression(DependencyProperty property) =>
            Bindings.TryGetValue(property, out var binding) ? new Data.BindingExpression(binding) : null;
        public bool IsLoaded { get; private set; }
        public void Load()
        {
            IsLoaded = true;
            Loading?.Invoke(this, EventArgs.Empty);
            Loaded?.Invoke(this, new RoutedEventArgs());
        }
        public void Unload()
        {
            IsLoaded = false;
            Unloaded?.Invoke(this, new RoutedEventArgs());
        }
        internal void RaiseStaleUnloadForTest() => Unloaded?.Invoke(this, new RoutedEventArgs());
        public void RaiseLayoutUpdated() => LayoutUpdated?.Invoke(this, EventArgs.Empty);
        public void InvalidateArrange()
        {
        }
    }
}

namespace Windows.UI.Xaml.Markup
{
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class ContentPropertyAttribute : Attribute
    {
        public string? Name { get; set; }
    }
}

namespace Windows.UI.Xaml.Data
{
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class BindableAttribute : Attribute;

    public sealed class BindingExpression(Binding binding)
    {
        public Binding ParentBinding { get; } = binding;
    }

    public static class BindingOperations
    {
        public static void SetBinding(DependencyObject target, DependencyProperty property, Binding binding) =>
            ((FrameworkElement)target).SetBinding(property, binding);
    }

    public interface IValueConverter
    {
        object Convert(object value, Type targetType, object parameter, string language);
        object ConvertBack(object value, Type targetType, object parameter, string language);
    }

    public enum BindingMode
    {
        OneWay,
        TwoWay,
        OneTime
    }

    public sealed class Binding
    {
        public object? Source
        {
            get; set;
        }
        public PropertyPath? Path
        {
            get; set;
        }
        public BindingMode Mode
        {
            get; set;
        }
    }
}

namespace Windows.UI.Xaml.Controls
{
    public class IconSource : DependencyObject;

    public class BitmapIconSource : IconSource
    {
        public Uri? UriSource
        {
            get; set;
        }
        public bool ShowAsMonochrome { get; set; } = true;
    }

    public class FontIconSource : IconSource
    {
        public double FontSize
        {
            get; set;
        }
        public string Glyph { get; set; } = string.Empty;
        public Media.FontFamily? FontFamily
        {
            get; set;
        }
    }

    public partial class Control : FrameworkElement
    {
        public static readonly DependencyProperty ForegroundProperty = DependencyProperty.Register(
            nameof(Foreground), typeof(Windows.UI.Xaml.Media.Brush), typeof(Control), new PropertyMetadata(null));

        public Windows.UI.Xaml.Media.Brush? Foreground
        {
            get => (Windows.UI.Xaml.Media.Brush?)GetValue(ForegroundProperty);
            set => SetValue(ForegroundProperty, value);
        }

        public static readonly DependencyProperty BackgroundProperty = DependencyProperty.Register(
            nameof(Background), typeof(Windows.UI.Xaml.Media.Brush), typeof(Control), new PropertyMetadata(null));

        public Windows.UI.Xaml.Media.Brush? Background
        {
            get => (Windows.UI.Xaml.Media.Brush?)GetValue(BackgroundProperty);
            set => SetValue(BackgroundProperty, value);
        }

        private readonly Dictionary<string, DependencyObject> _templateParts = [];

        public object? DefaultStyleKey
        {
            get; set;
        }

        internal void SetTemplatePart(string name, DependencyObject part) => _templateParts[name] = part;

        internal void ApplyTemplateForTest() => OnApplyTemplate();

        protected virtual DependencyObject? GetTemplateChild(string childName)
            => _templateParts.TryGetValue(childName, out var part) ? part : null;

        protected virtual void OnApplyTemplate()
        {
        }
    }

    public class ContentControl : Control
    {
        public static readonly DependencyProperty ContentProperty = DependencyProperty.Register(
            nameof(Content), typeof(object), typeof(ContentControl),
            new PropertyMetadata(null, (sender, args) => AttachSingleParentChild(sender, args.OldValue, args.NewValue)));

        public object? Content
        {
            get => GetValue(ContentProperty);
            set => SetValue(ContentProperty, value);
        }
    }

    public class UserControl : Control
    {
        public object? Content
        {
            get; set;
        }
    }

    public partial class ContentPresenter : FrameworkElement
    {
        public static readonly DependencyProperty ContentProperty = DependencyProperty.Register(
            nameof(Content), typeof(object), typeof(ContentPresenter),
            new PropertyMetadata(null, (sender, args) =>
            {
                if (sender.GetType() == typeof(ContentPresenter))
                {
                    AttachSingleParentChild(sender, args.OldValue, args.NewValue);
                }
            }));
        public static readonly DependencyProperty ForegroundProperty = DependencyProperty.Register(
            nameof(Foreground), typeof(Windows.UI.Xaml.Media.Brush), typeof(ContentPresenter), new PropertyMetadata(null));

        public Windows.UI.Xaml.Media.Brush? Foreground
        {
            get => (Windows.UI.Xaml.Media.Brush?)GetValue(ForegroundProperty);
            set => SetValue(ForegroundProperty, value);
        }

        public object? Content
        {
            get => GetValue(ContentProperty);
            set => SetValue(ContentProperty, value);
        }
    }

    public enum Stretch
    {
        Fill,
        Uniform,
        UniformToFill
    }

    public enum StretchDirection
    {
        UpOnly,
        DownOnly,
        Both
    }
}

namespace Windows.UI.Xaml.Documents
{
    public class TextElement : DependencyObject
    {
        public static readonly DependencyProperty ForegroundProperty = DependencyProperty.Register(
            nameof(Foreground), typeof(Windows.UI.Xaml.Media.Brush), typeof(TextElement), new PropertyMetadata(null));

        public Windows.UI.Xaml.Media.Brush? Foreground
        {
            get => (Windows.UI.Xaml.Media.Brush?)GetValue(ForegroundProperty);
            set => SetValue(ForegroundProperty, value);
        }
    }
}

namespace Windows.UI.Xaml.Media
{
    public sealed class FontFamily(string source)
    {
        public string Source { get; } = source;
    }
}

// The portable harness checks icon metadata and source ownership, not font rendering.
namespace FluentIcons.Uwp
{
    public class FluentIconSource : Windows.UI.Xaml.Controls.FontIconSource
    {
        public FluentIcons.Common.Icon Icon
        {
            get; set;
        }
        public FluentIcons.Common.IconSize IconSize
        {
            get; set;
        }

        public FluentIcons.Common.IconVariant IconVariant { get; set; }
        protected virtual Windows.UI.Xaml.Media.FontFamily IconFont =>
            new("ms-appx:///FluentIcons.Uwp/Assets/FluentSystemIcons-Size20.otf#Fluent System Icons Size20");

        public FluentIconSource() => FontFamily = IconFont;
    }
}
