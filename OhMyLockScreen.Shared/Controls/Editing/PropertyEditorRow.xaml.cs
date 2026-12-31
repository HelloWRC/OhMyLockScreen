using Microsoft.Extensions.Logging;
using OhMyLockScreen.Core;
using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Abstractions.Controls;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using static OhMyLockScreen.Shared.Controls.Editing.PropertyEditorTemplates;

namespace OhMyLockScreen.Shared.Controls.Editing;

public sealed partial class PropertyEditorRow : UserControl
{
    private PropertySection? _section;
    private FeatureSettingsControlBase? _host;
    private EditorField? _field;
    private PropertyEditorValue? _value;
    private readonly List<IPropertyEditor> _editors = [];
    private PropertyEditorContext? _context;
    private CancellationTokenSource? _lifetime;
    private bool _refreshing;
    private bool _refreshPending;

    public PropertyEditorRow()
    {
        InitializeComponent();
        SizeChanged += (_, _) => UpdateLayoutMode();
        Extra.SizeChanged += (_, _) => UpdateLayoutMode();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(object), typeof(PropertyEditorRow), new PropertyMetadata(null, OnChanged));

    public object? Source
    {
        get => (object?)GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    public static readonly DependencyProperty PropertyNameProperty = DependencyProperty.Register(
        nameof(PropertyName), typeof(string), typeof(PropertyEditorRow), new PropertyMetadata("", OnChanged));

    public string PropertyName
    {
        get => (string)GetValue(PropertyNameProperty);
        set => SetValue(PropertyNameProperty, value);
    }

    public static readonly DependencyProperty EditorProperty = DependencyProperty.Register(
        nameof(Editor), typeof(UIElement), typeof(PropertyEditorRow), new PropertyMetadata(null, OnChanged));

    public UIElement? Editor
    {
        get => (UIElement?)GetValue(EditorProperty);
        set => SetValue(EditorProperty, value);
    }

    public static readonly DependencyProperty SuffixProperty = DependencyProperty.Register(
        nameof(Suffix), typeof(UIElement), typeof(PropertyEditorRow), new PropertyMetadata(null, OnChanged));

    public UIElement? Suffix
    {
        get => (UIElement?)GetValue(SuffixProperty);
        set => SetValue(SuffixProperty, value);
    }

    public bool ShowJsDriver
    {
        get;
        set
        {
            field = value;
            if (IsLoaded) Refresh();
        }
    } = true;

    internal double LabelWidth { get; private set; }
    internal object? BoundSource => _value?.Source;

    internal void SetLabelWidth(double width)
    {
        LabelColumn.Width = new GridLength(width);
        UpdateLayoutMode();
    }

    private void UpdateLayoutMode()
    {
        var width = LabelColumn.Width.IsAuto ? LabelWidth : LabelColumn.Width.Value;
        var stack = Driver.Visibility == Visibility.Visible && ActualWidth - width - Extra.ActualWidth - Driver.Width < 108;
        VisualStateManager.GoToState(this, stack ? "Stacked" : "Inline", false);
    }

    private static void OnChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var row = (PropertyEditorRow)sender;
        if (args.Property == EditorProperty && !row.IsLoaded) row.Input.Content = row.Editor;
        if (row.IsLoaded) row.Refresh();
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        for (var parent = VisualTreeHelper.GetParent(this); parent != null; parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is PropertySection section) _section ??= section;
            if (parent is FeatureSettingsControlBase host)
            {
                _host = host;
                break;
            }
        }

        _section?.Attach(this);
        Refresh();
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        if (IsLoaded) return;
        EndBinding();
        _editors.Clear();
        if (_value != null) _value.Source.BaseValueChanged -= OnBaseValueChanged;
        _section?.Detach(this);
        _section = null;
        _host = null;
    }

    private void Disconnect()
    {
        _editors.Clear();
        _value = null;
        _field = null;
        Driver.Source = null;
        // 切换设置对象时保留专用输入框的视觉树，画布可以立即把焦点交还给同一字段。
        if (Input.Content is PropertyEditorValue || !ReferenceEquals(Input.Content, Editor))
        {
            Input.Content = null;
            Input.ContentTemplate = null;
        }
    }

    internal void Refresh()
    {
        if (_refreshing)
        {
            _refreshPending = true;
            return;
        }

        _refreshing = true;
        try
        {
            do
            {
                _refreshPending = false;
                RefreshCore();
            }
            while (_refreshPending && IsLoaded);
        }
        finally
        {
            _refreshing = false;
        }
    }

    private void RefreshCore()
    {
        var current = Source ?? _section?.Source;
        var reuse = _value != null && current?.GetType() == _value.Source.GetType()
            && _value.Property.Name == PropertyName && ReferenceEquals(_value.Host, _host)
            && ReferenceEquals(Input.Content, Editor ?? (object)_value) && ReferenceEquals(Extra.Content, Suffix);
        if (!reuse || !ReferenceEquals(_value!.Source, current)) EndBinding();
        if (_value != null) _value.Source.BaseValueChanged -= OnBaseValueChanged;
        if (reuse && current is IManagedObject next)
        {
            if (ReferenceEquals(_value!.Source, next))
                _value.Refresh();
            else
                _value.Rebind(next);
            next.BaseValueChanged += OnBaseValueChanged;
            Driver.Source = ShowJsDriver ? next : null;
            UpdateConditions();
            BeginBinding();
            return;
        }

        Disconnect();
        if (current is not IManagedObject source
            || !ManagedProperty.GetRegistered(source.GetType()).TryGetValue(PropertyName, out var property))
        {
            Visibility = Visibility.Collapsed;
            _section?.Align();
            return;
        }

        _field = EditorField.Get(property);
        _value = new PropertyEditorValue(source, _field, _host);
        Label.Text = _value.Label;
        Driver.Label = _value.Label;
        Driver.PropertyName = property.Name;
        Driver.Source = ShowJsDriver ? source : null;
        Label.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        LabelWidth = Math.Ceiling(Label.DesiredSize.Width);
        ToolTipService.SetToolTip(LayoutRoot, _field.Metadata.Description);
        Extra.Content = Suffix;
        Extra.Visibility = Suffix == null ? Visibility.Collapsed : Visibility.Visible;
        if (Editor != null)
        {
            Input.Content = Editor;
        }
        else
        {
            var template = ResolveTemplate(_value);
            if (template == null)
            {
                IAppHost.TryGetService<ILogger<PropertyEditorRow>>()?.LogWarning(
                    "属性 {Owner}.{Property} 缺少可用的编辑模板 {Template}",
                    property.OwnerType.FullName, property.Name, _field.Metadata.Template);
            }
            Input.ContentTemplate = template ?? (DataTemplate)Resources["Unavailable"];
            Input.Content = _value;
        }
        source.BaseValueChanged += OnBaseValueChanged;
        UpdateConditions();
        BeginBinding();
    }

    private DataTemplate? ResolveTemplate(PropertyEditorValue value)
    {
        try
        {
            return FindTemplate(value);
        }
        catch (Exception exception)
        {
            IAppHost.TryGetService<ILogger<PropertyEditorRow>>()?.LogWarning(exception,
                "无法加载属性 {Property} 的编辑器资源", value.Property.Name);
            return null;
        }
    }

    private DataTemplate? FindTemplate(PropertyEditorValue value)
    {
        var type = value.Property.ValueType;
        var id = value.Metadata.Template;
        var hasOptions = value.Metadata.OptionsProvider != null;
        var key = id ?? (hasOptions ? Options : DefaultFor(type));
        if (key != null && Supports(key, type, hasOptions))
        {
            // 在模板绑定之前解析插件选项，避免提供者失败导致整个属性面板无法打开。
            if (hasOptions && key is Options or PropertyEditorTemplates.ComboBox or Segmented)
                _ = value.Options;
            return (DataTemplate)Resources[key == Options ? PropertyEditorTemplates.ComboBox : key];
        }

        var registrations = IAppHost.TryGetService<IEnumerable<Registration>>();
        var entry = registrations?.FirstOrDefault(item => item.ValueType == type &&
            (id != null ? id == item.Id : item.IsDefault));
        if (entry == null) return null;
        for (DependencyObject? node = this; node != null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is FrameworkElement element && element.Resources.TryGetValue(entry.ResourceKey, out var local))
                return local as DataTemplate;
        }
        return Application.Current.Resources.TryGetValue(entry.ResourceKey, out var global) ? global as DataTemplate : null;
    }

    private void OnTextFocusChanged(object sender, RoutedEventArgs args)
    {
        var text = (TextBox)sender;
        if (text.FocusState == FocusState.Unfocused)
            text.FontSize = Label.FontSize;
        else
            text.ClearValue(FontSizeProperty);
    }

    private void BeginBinding()
    {
        if (_context != null || _value == null || !IsLoaded) return;
        RegisterEditor(Editor ?? Input.ContentTemplateRoot);
        RegisterEditor(Suffix);
        if (Editor == null && Input.ContentTemplateRoot == null && Visibility == Visibility.Visible)
        {
            // DataTemplate 的根控件可能在属性行 Loaded 之后才创建。
            Input.LayoutUpdated -= OnTemplateReady;
            Input.LayoutUpdated += OnTemplateReady;
        }

        if (_editors.Count == 0) return;
        _lifetime = new CancellationTokenSource();
        _context = new PropertyEditorContext(_value, _lifetime.Token);
        foreach (var participant in _editors) Notify(participant, _context, changing: false);
    }

    private void OnTemplateReady(object sender, object args)
    {
        Input.LayoutUpdated -= OnTemplateReady;
        if (Input.ContentTemplateRoot is not { } root) return;
        RegisterEditor(root);
        BeginBinding();
    }

    private void OnInputSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (IsLoaded && Editor == null && Input.ContentTemplateRoot is { } editor)
        {
            RegisterEditor(editor);
            BeginBinding();
        }
    }

    private void RegisterEditor(object? element)
    {
        var editor = element switch
        {
            IPropertyEditor participant => participant,
            ComboBox combo => new PopupEditor(combo),
            Button { Flyout: not null } button => new PopupEditor(button),
            _ => null
        };
        if (editor == null || _editors.Contains(editor)) return;
        _editors.Add(editor);
        if (_context != null) Notify(editor, _context, changing: false);
    }

    private void OnPartLoaded(object sender, RoutedEventArgs args)
    {
        RegisterEditor(sender);
        BeginBinding();
    }

    private void EndBinding()
    {
        Input.LayoutUpdated -= OnTemplateReady;
        if (_context == null) return;
        var old = _context;
        var lifetime = _lifetime!;
        _context = null;
        _lifetime = null;
        foreach (var editor in _editors) Notify(editor, old, changing: true);
        try
        {
            lifetime.Cancel();
        }
        catch (AggregateException exception)
        {
            IAppHost.TryGetService<ILogger<PropertyEditorRow>>()?.LogWarning(exception, "取消属性编辑器任务失败");
        }
        finally
        {
            lifetime.Dispose();
        }
    }

    private static void Notify(IPropertyEditor editor, PropertyEditorContext context, bool changing)
    {
        try
        {
            if (changing) editor.OnPropertyChanging(context);
            else editor.OnPropertyChanged(context);
        }
        catch (Exception exception)
        {
            IAppHost.TryGetService<ILogger<PropertyEditorRow>>()?.LogWarning(exception,
                "属性编辑器 {Editor} 的绑定回调失败，属性 {Property}", editor.GetType().FullName, context.Property.Name);
        }
    }

    private void OnBaseValueChanged(object? sender, BaseValueChangedEventArgs args)
    {
        if (_field == null || _value == null || !ReferenceEquals(sender, _value.Source)) return;
        if (_field.Property == args.Property) _value.Refresh();
        if (_field.Visible?.Property == args.Property.Name || _field.Enabled?.Property == args.Property.Name)
            UpdateConditions();
    }

    private void UpdateConditions()
    {
        if (_field == null || _value == null) return;
        Visibility = !_field.Metadata.Hidden && _field.Matches(_value.Source, _field.Visible)
            ? Visibility.Visible : Visibility.Collapsed;
        Input.IsEnabled = _field.Matches(_value.Source, _field.Enabled);
        _section?.Align();
    }
}
