using System.ComponentModel;
using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Models;
using OhMyLockScreen.Shared.Models.Scripting;
using Windows.System;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Automation;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Media;

namespace OhMyLockScreen.Shared.Controls.Editing;

internal interface IJsDriverEditor
{
    void EditDriver(ManagedObject owner, ManagedProperty property, string label);
}

public sealed partial class JsDriverActions : ToggleButton
{
    private ManagedObject? _owner;
    private ManagedProperty? _property;
    private IJsDriverEditor? _editor;
    private string _label = "";

    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(object), typeof(JsDriverActions), new PropertyMetadata(null, OnBindingChanged));

    public static readonly DependencyProperty PropertyNameProperty = DependencyProperty.Register(
        nameof(PropertyName), typeof(string), typeof(JsDriverActions), new PropertyMetadata("", OnBindingChanged));

    public object? Source
    {
        get => GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    public string PropertyName
    {
        get => (string)GetValue(PropertyNameProperty);
        set => SetValue(PropertyNameProperty, value);
    }

    public string? Label
    {
        get; set;
    }

    public JsDriverActions() => InitializeComponent();

    private static void OnBindingChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var actions = (JsDriverActions)sender;
        if (actions.IsLoaded)
        {
            actions.Bind();
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        for (var parent = VisualTreeHelper.GetParent(this); parent != null; parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is not IJsDriverEditor editor)
            {
                continue;
            }

            _editor = editor;
            break;
        }
        Bind();
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        if (IsLoaded)
        {
            return;
        }

        Unbind();
        _editor = null;
    }

    private void Unbind()
    {
        if (_owner == null)
        {
            return;
        }

        _owner.PropertyChanged -= OnPropertyChanged;
        _owner.JsDriverErrorChanged -= OnErrorChanged;
        _owner = null;
        _property = null;
    }

    private void Bind()
    {
        Unbind();
        if (_editor == null || Source is not ManagedObject owner || string.IsNullOrEmpty(PropertyName) ||
            !ManagedProperty.GetRegistered(owner.GetType()).TryGetValue(PropertyName, out var property))
        {
            Visibility = Visibility.Collapsed;
            return;
        }

        _owner = owner;
        _property = property;
        _label = string.IsNullOrEmpty(Label) ? property.Name : Label;
        owner.PropertyChanged += OnPropertyChanged;
        owner.JsDriverErrorChanged += OnErrorChanged;
        Visibility = Visibility.Visible;
        Refresh();
    }

    private void OnPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(ManagedObject.JsDrivers))
        {
            Refresh();
        }
    }

    private void OnErrorChanged(ManagedProperty property)
    {
        if (_property == property)
        {
            Refresh();
        }
    }

    private void Refresh()
    {
        if (_owner == null || _property == null)
        {
            return;
        }

        var enabled = _owner.GetJsDriver(_property)?.Enabled == true;
        IsChecked = enabled;
        var error = _owner.GetJsDriverError(_property);
        ScriptIcon.Style = error != null ? (Style)Resources["FailedDriverIcon"]
            : enabled ? (Style)Resources["ActiveDriverIcon"] : null;
        var action = enabled ? $"编辑{_label}驱动器" : $"启用并编辑{_label}驱动器";
        var hint = enabled ? $"{action}（Alt + 单击关闭）" : action;
        AutomationProperties.SetName(this, action);
        ToolTipService.SetToolTip(this, error == null ? hint : $"{hint}\n{error}");
    }

    protected override void OnToggle()
    {
        var alt = Window.Current?.CoreWindow is { } window &&
                  (window.GetKeyState(VirtualKey.Menu) & CoreVirtualKeyStates.Down) != 0;
        ActivateDriver(alt);
    }

    private void ActivateDriver(bool alt)
    {
        if (_owner is not { } owner || _property is not { } property || _editor is not { } editor)
        {
            return;
        }

        // 选中状态只反映配置。普通点击已启用的驱动器时，保持当前闭包和临时值。
        var current = owner.GetJsDriver(property);
        if (current is { Enabled: true } && alt)
        {
            owner.SetJsDriver(property, current with { Enabled = false });
            return;
        }
        if (current is not { Enabled: true })
        {
            owner.SetJsDriver(property, current == null ? new JsDriverDefinition() : current with { Enabled = true });
        }

        editor.EditDriver(owner, property, _label);
    }
}
