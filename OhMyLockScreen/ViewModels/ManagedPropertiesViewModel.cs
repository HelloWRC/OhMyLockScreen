using System.Collections.Specialized;
using System.ComponentModel;
using System.Reactive.Disposables;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Abstractions.Models.FeatureHost;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Attributes.Schema;
using OhMyLockScreen.Shared.Models;
using OhMyLockScreen.Shared.Models.FeatureHost;
using OhMyLockScreen.Shared.Models.Scene;
using OhMyLockScreen.Shared.Services.FeatureHost;
using OhMyLockScreen.Shared.Services.Scene;

namespace OhMyLockScreen.ViewModels;

public sealed partial class ManagedPropertyRow : ObservableObject
{
    private readonly IManagedObject _owner;
    private readonly ManagedProperty _property;

    internal ManagedPropertyRow(IManagedObject owner, ManagedProperty property)
    {
        _owner = owner;
        _property = property;
        Refresh();
    }

    public string Name => _property.Name;
    public string OwnerType => _property.OwnerType.Name;
    public string Identifier => $"{_property.OwnerType.FullName}.{Name}Property";
    public string ValueType => ManagedPropertyFormatter.TypeName(_property.ValueType);
    public string DefaultValue => ManagedPropertyFormatter.DefaultValue(_property);
    public string Description
    {
        get => field ??= _property.PropertyInfo.GetCustomAttribute<SchemaAnnotationAttribute>()?.Description ?? "";
    }
    public bool HasDescription => !string.IsNullOrEmpty(Description);
    public string Coerce => _property.Declaration.Coerce ?? "无";
    public string Dependencies => _property.DependentProperties.Count == 0
        ? "无" : string.Join(", ", _property.DependentProperties);

    public string BaseValue
    {
        get;
        private set => SetProperty(ref field, value);
    } = "";

    public string EffectiveValue
    {
        get;
        private set => SetProperty(ref field, value);
    } = "";

    public bool IsDifferent
    {
        get;
        private set => SetProperty(ref field, value);
    }

    internal void Refresh()
    {
        var configured = _property.GetBaseValue(_owner);
        var actual = _property.PropertyInfo.GetValue(_owner);
        BaseValue = ManagedPropertyFormatter.Format(configured);
        IsDifferent = !Equals(configured, actual);
        EffectiveValue = IsDifferent ? ManagedPropertyFormatter.Format(actual) : BaseValue;
    }
}

public sealed record ManagedPropertyGroup(string Title, IReadOnlyList<ManagedPropertyRow> Rows);

internal sealed class ManagedPropertiesViewModel(
    ComponentRegistryService components,
    FeatureRegistryService features) : ObservableObject, IDisposable
{
    private readonly CompositeDisposable _subscriptions = new();
    private INode? _selected;

    public IReadOnlyList<ManagedPropertyGroup> Groups
    {
        get;
        private set => SetProperty(ref field, value);
    } = [];

    public string Title => GetObjectName(_selected, components);

    internal static string GetObjectName(INode? node, ComponentRegistryService components) => node switch
    {
        LayerSettings layer => string.IsNullOrWhiteSpace(layer.BaseValues.Name) ? "图层" : layer.BaseValues.Name,
        ComponentSettings component => string.IsNullOrWhiteSpace(component.BaseValues.Name)
            ? components.Find(component.Id)?.Name ?? component.Id : component.BaseValues.Name,
        SceneSettings scene => scene.Name,
        _ => ""
    };

    public void Select(INode? node)
    {
        if (ReferenceEquals(_selected, node)) return;
        _selected = node;
        Rebuild();
    }

    private void Rebuild()
    {
        _subscriptions.Clear();
        var groups = new List<ManagedPropertyGroup>();
        if (_selected != null)
        {
            if (_selected is ComponentSettings component)
            {
                AddGroup("组件", component);
                AddGroup(components.Find(component.Id)?.Name ?? component.Id, component.Settings);
            }
            else
            {
                AddGroup(_selected is LayerSettings ? "图层" : "场景", _selected);
            }

            if (_selected is IFeatureContainer container)
            {
                WatchCollection(container.Features);
                var counts = new Dictionary<string, int>();
                foreach (var feature in container.Features)
                {
                    var name = features.Find(feature.Id)?.Name ?? feature.Id;
                    var index = counts.GetValueOrDefault(name) + 1;
                    counts[name] = index;
                    AddGroup(index == 1 ? name : $"{name} ({index})", feature, feature.Settings);
                }
            }
        }

        Groups = groups;
        OnPropertyChanged(nameof(Title));

        void AddGroup(string title, object? model, object? settings = null)
        {
            var rows = new List<ManagedPropertyRow>();
            Observe(model, rows);
            Observe(settings, rows);
            if (rows.Count > 0)
            {
                groups.Add(new ManagedPropertyGroup(title, rows));
            }

            if (model is ILayoutSettings layout)
            {
                WatchCollection(layout.Rows);
                WatchCollection(layout.Columns);
                for (var i = 0; i < layout.Rows.Count; i++)
                {
                    AddGroup($"网格 · 第 {i + 1} 行", layout.Rows[i]);
                }
                for (var i = 0; i < layout.Columns.Count; i++)
                {
                    AddGroup($"网格 · 第 {i + 1} 列", layout.Columns[i]);
                }
            }
        }
    }

    private void WatchCollection(INotifyCollectionChanged collection)
    {
        NotifyCollectionChangedEventHandler handler = (_, _) => Rebuild();
        collection.CollectionChanged += handler;
        _subscriptions.Add(Disposable.Create(() => collection.CollectionChanged -= handler));
    }

    private void Observe(object? model, List<ManagedPropertyRow> target)
    {
        if (model is not INotifyPropertyChanged source) return;

        var rows = new Dictionary<string, ManagedPropertyRow>();
        if (source is IManagedObject owner)
        {
            foreach (var property in ManagedProperty.GetRegistered(owner.GetType()).Values.OrderBy(p => p.Name, StringComparer.Ordinal))
            {
                var row = new ManagedPropertyRow(owner, property);
                rows.Add(row.Name, row);
                target.Add(row);
            }

            // 被覆盖的设置值发生变化时，渲染用的 PropertyChanged 不会触发。
            void OnBaseValueChanged(object? sender, BaseValueChangedEventArgs args)
            {
                if (args.Property.HasTemporaryValue(owner))
                {
                    rows[args.Property.Name].Refresh();
                }
                if (ReferenceEquals(source, _selected) && args.Property.Name == nameof(LayerSettings.Name))
                {
                    OnPropertyChanged(nameof(Title));
                }
            }

            owner.BaseValueChanged += OnBaseValueChanged;
            _subscriptions.Add(Disposable.Create(() => owner.BaseValueChanged -= OnBaseValueChanged));

            // 同值覆盖和清除不产生 PropertyChanged，仍需更新覆盖标记与清除按钮。
            if (owner is ManagedObject managed)
            {
                void OnPresenceChanged(ManagedProperty property) => rows[property.Name].RefreshPresence();
                managed.TemporaryValuePresenceChanged += OnPresenceChanged;
                _subscriptions.Add(Disposable.Create(() => managed.TemporaryValuePresenceChanged -= OnPresenceChanged));
            }
        }

        void OnChanged(object? sender, PropertyChangedEventArgs args)
        {
            var name = args.PropertyName;
            if (string.IsNullOrEmpty(name)
                || source is IFeatureContainer && name == nameof(IFeatureContainer.Features)
                || source is ComponentSettings or FeatureInfo && name is "Id" or "Settings"
                || source is ILayoutSettings && name is "Rows" or "Columns")
            {
                Rebuild();
            }
            else if (rows.TryGetValue(name, out var row))
            {
                row.Refresh();
            }
            else if (source is SceneSettings && name == nameof(SceneSettings.Name))
            {
                OnPropertyChanged(nameof(Title));
            }
        }

        source.PropertyChanged += OnChanged;
        _subscriptions.Add(Disposable.Create(() => source.PropertyChanged -= OnChanged));
    }

    public void Dispose()
    {
        Select(null);
        _subscriptions.Dispose();
    }
}
