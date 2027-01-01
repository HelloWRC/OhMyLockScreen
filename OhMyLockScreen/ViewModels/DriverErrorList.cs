using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Reactive.Disposables;
using System.Reflection;
using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Attributes.Editing;
using OhMyLockScreen.Shared.Models;
using OhMyLockScreen.Shared.Models.FeatureHost;
using OhMyLockScreen.Shared.Models.Scene;
using OhMyLockScreen.Shared.Models.Scripting;
using OhMyLockScreen.Shared.Services.Scene;

namespace OhMyLockScreen.ViewModels;

public sealed class DriverErrorRow
{
    internal DriverErrorRow(INode node, ManagedObject owner, ManagedProperty property, JsDriverError error, string name)
    {
        Node = node;
        Owner = owner;
        Property = property;
        Error = error;
        ObjectName = name;
        Label = property.PropertyInfo.GetCustomAttribute<EditorPropertyAttribute>()?.Name ?? (owner, property.Name) switch
        {
            (GridElement, nameof(GridElement.Mode)) => "尺寸模式",
            (GridElement, nameof(GridElement.Value)) => "尺寸",
            (FeatureInfo, nameof(FeatureInfo.IsEnabled)) => "特性启用状态",
            _ => property.Name
        };
    }

    internal INode Node { get; }
    internal ManagedObject Owner { get; }
    internal ManagedProperty Property { get; }
    internal JsDriverError Error { get; }

    public string ObjectName { get; }
    public string Label { get; }
    public string Message => Error.Message;
    public string Kind => Error.Kind switch
    {
        JsDriverErrorKind.Syntax => "语法",
        JsDriverErrorKind.Initialization => "初始化",
        JsDriverErrorKind.Limit => "执行超限",
        _ => "运行时"
    };
    public string Line => Error.Line?.ToString() ?? "—";
    public string Column => Error.Column?.ToString() ?? "—";
    public string Details => $"{Kind} · {Line}:{Column} · {ObjectName} / {Label}";
    public string Tooltip => $"{Details}\n{Message}";
}

internal sealed class DriverErrorList : IDisposable
{
    private readonly SceneEditorViewModel _editor;
    private readonly ComponentRegistryService _components;
    private readonly CompositeDisposable _subscriptions = new();

    public ObservableCollection<DriverErrorRow> Rows { get; } = [];

    public DriverErrorList(SceneEditorViewModel editor, ComponentRegistryService components)
    {
        _editor = editor;
        _components = components;
        editor.SettingsGraphChanged += OnGraphChanged;
        Rebuild();
    }

    private void OnGraphChanged(IReadOnlySet<object> objects) => Rebuild();

    private void Rebuild()
    {
        _subscriptions.Clear();
        Rows.Clear();
        foreach (var (setting, node) in _editor.SettingsNodes)
        {
            if (ReferenceEquals(setting, node))
            {
                INotifyPropertyChanged names = node switch
                {
                    ComponentSettings component => component.BaseValues,
                    LayerSettings layer => layer.BaseValues,
                    _ => node
                };
                void OnRenamed(object? sender, PropertyChangedEventArgs args)
                {
                    if (args.PropertyName is not (nameof(SceneSettings.Name) or null or "")) return;
                    for (var i = 0; i < Rows.Count; i++)
                    {
                        var row = Rows[i];
                        if (ReferenceEquals(row.Node, node))
                        {
                            Rows[i] = CreateRow(node, row.Owner, row.Property, row.Error);
                        }
                    }
                }

                names.PropertyChanged += OnRenamed;
                _subscriptions.Add(Disposable.Create(() => names.PropertyChanged -= OnRenamed));
            }

            if (setting is not ManagedObject owner) continue;

            void OnErrorChanged(ManagedProperty property)
            {
                var previous = Rows.FirstOrDefault(row => ReferenceEquals(row.Owner, owner) && row.Property == property);
                if (owner.GetJsDriverDiagnostic(property) is { } error)
                {
                    var row = CreateRow(node, owner, property, error);
                    if (previous == null) Rows.Add(row);
                    else Rows[Rows.IndexOf(previous)] = row;
                }
                else if (previous != null)
                {
                    Rows.Remove(previous);
                }
            }

            owner.JsDriverErrorChanged += OnErrorChanged;
            _subscriptions.Add(Disposable.Create(() => owner.JsDriverErrorChanged -= OnErrorChanged));
            if (owner.JsDrivers == null) continue;
            foreach (var property in ManagedProperty.GetRegistered(owner.GetType()).Values)
            {
                if (owner.GetJsDriverDiagnostic(property) is { } error)
                {
                    Rows.Add(CreateRow(node, owner, property, error));
                }
            }
        }
    }

    private DriverErrorRow CreateRow(INode node, ManagedObject owner, ManagedProperty property, JsDriverError error)
    {
        var name = ManagedPropertiesViewModel.GetObjectName(node, _components);
        var layout = node as ILayoutSettings ?? (node as ComponentSettings)?.Settings as ILayoutSettings;
        if (owner is GridElement track && layout != null)
        {
            var index = layout.Rows.IndexOf(track);
            if (index >= 0) name += $" / 第 {index + 1} 行";
            else if ((index = layout.Columns.IndexOf(track)) >= 0) name += $" / 第 {index + 1} 列";
        }

        return new DriverErrorRow(node, owner, property, error, name);
    }

    public void Dispose()
    {
        _editor.SettingsGraphChanged -= OnGraphChanged;
        _subscriptions.Dispose();
        Rows.Clear();
    }
}
