using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Reflection;
using System.Reactive.Disposables;
using OhMyLockScreen.Core.Properties;

namespace OhMyLockScreen.Core.Helpers;
/// <summary>跟踪设置树的属性、集合及可替换子模型；释放时解除整棵树的订阅。</summary>
public sealed class ObservableSettingsGraph : IDisposable
{
    private readonly object _root;
    private readonly Action<object, string?, bool> _changed;
    private readonly Action<object, string?>? _temporaryChanged;
    private readonly Action<IReadOnlySet<object>>? _graphChanged;
    private readonly Action<object, object?>? _visited;
    private readonly CompositeDisposable _subscriptions = new();
    private bool _disposed;
    public ObservableSettingsGraph(object root, Action<object, string?, bool> changed)
        : this(root, changed, null)
    {
    }

    public ObservableSettingsGraph(object root, Action<object, string?, bool> changed, Action<object, string?>? temporaryChanged)
        : this(root, changed, temporaryChanged, null)
    {
    }

    internal ObservableSettingsGraph(object root, Action<object, string?, bool> changed,
        Action<object, string?>? temporaryChanged, Action<IReadOnlySet<object>>? graphChanged,
        Action<object, object?>? visited = null)
    {
        _root = root;
        _changed = changed;
        _temporaryChanged = temporaryChanged;
        _graphChanged = graphChanged;
        _visited = visited;
        Subscribe();
    }

    private void Subscribe()
    {
        _subscriptions.Clear();
        var visited = new HashSet<object>(ReferenceEqualityComparer.Instance);
        Visit(_root, null, visited);
        _graphChanged?.Invoke(visited);
    }

    private void Visit(object? value, object? parent, HashSet<object> visited)
    {
        if (value == null || value is string || !visited.Add(value))
        {
            return;
        }

        _visited?.Invoke(value, parent);
        if (value is INotifyCollectionChanged collection)
        {
            NotifyCollectionChangedEventHandler handler = (_, _) => OnChanged(value, null, true);
            collection.CollectionChanged += handler;
            _subscriptions.Add(Disposable.Create(() => collection.CollectionChanged -= handler));
        }

        if (value is IEnumerable items)
        {
            foreach (var item in items)
            {
                Visit(item, value, visited);
            }

            return;
        }

        if (value is not INotifyPropertyChanged model)
        {
            return;
        }

        var managed = model as IManagedObject;
        if (managed != null)
        {
            EventHandler<BaseValueChangedEventArgs> handler = (_, args) => OnChanged(value, args.Property.Name, false);
            managed.BaseValueChanged += handler;
            _subscriptions.Add(Disposable.Create(() => managed.BaseValueChanged -= handler));
        }

        PropertyChangedEventHandler propertyHandler = (_, args) =>
        {
            // 托管属性的持久化只订阅基础值，派生通知不能再次触发保存。
            if (args is ManagedPropertyChangedEventArgs change)
            {
                if (change.IsTemporary && !_disposed)
                {
                    _temporaryChanged?.Invoke(value, args.PropertyName);
                }
                return;
            }
            OnChanged(value, args.PropertyName, false);
        };
        model.PropertyChanged += propertyHandler;
        _subscriptions.Add(Disposable.Create(() => model.PropertyChanged -= propertyHandler));
        foreach (var property in value.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.CanRead && property.GetIndexParameters().Length == 0 && CanContainSettings(property.PropertyType))
            {
                if (managed != null && property.Name == "BaseValues")
                {
                    continue;
                }

                var child = managed != null && ManagedProperty.GetRegistered(value.GetType()).TryGetValue(property.Name, out var descriptor)
                    ? descriptor.GetBaseValue(managed)
                    : property.GetValue(value);
                Visit(child, value, visited);
            }
        }
    }

    private void OnChanged(object sender, string? property, bool isCollection)
    {
        if (_disposed || sender is Models.Ruleset.IRuleState && property == nameof(Models.Ruleset.IRuleState.State))
        {
            return;
        }

        if (isCollection || string.IsNullOrEmpty(property) || sender.GetType().GetProperty(property)?.PropertyType is { } type && CanContainSettings(type))
        {
            Subscribe();
        }

        _changed(sender, property, isCollection);
    }

    private static bool CanContainSettings(Type type) => typeof(INotifyPropertyChanged).IsAssignableFrom(type) || typeof(INotifyCollectionChanged).IsAssignableFrom(type) || type.IsInterface || type == typeof(object);
    public void Dispose()
    {
        _disposed = true;
        _subscriptions.Dispose();
    }
}
