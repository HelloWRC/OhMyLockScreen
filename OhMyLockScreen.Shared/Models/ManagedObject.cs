using System.Collections.Immutable;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Models.Scripting;

namespace OhMyLockScreen.Shared.Models;

public abstract class ManagedObject : ObservableObject, IManagedObject, ITemporaryValueTarget
{
    private ManagedBaseValues? _baseValues;
    private ImmutableDictionary<string, JsDriverDefinition>? _jsDrivers;
    private Dictionary<ManagedProperty, JsDriverError>? _driverErrors;
    private int _temporaryCount;

    public event EventHandler<BaseValueChangedEventArgs>? BaseValueChanged;
    internal event Action<ManagedProperty>? TemporaryValuePresenceChanged;
    internal event Action<ManagedProperty>? JsDriverErrorChanged;

    internal string? GetJsDriverError(ManagedProperty property) => GetJsDriverDiagnostic(property)?.Message;

    internal JsDriverError? GetJsDriverDiagnostic(ManagedProperty property) => _driverErrors?.GetValueOrDefault(property);

    internal void SetJsDriverError(ManagedProperty property, JsDriverError? error)
    {
        if (error == null)
        {
            if (_driverErrors?.Remove(property) != true)
            {
                return;
            }
        }
        else
        {
            if (GetJsDriverDiagnostic(property) == error)
            {
                return;
            }

            (_driverErrors ??= [])[property] = error;
        }
        JsDriverErrorChanged?.Invoke(property);
    }

    [JsonIgnore]
    public bool HasTemporaryValues => _temporaryCount != 0;

    [JsonInclude]
    [JsonPropertyName("$jsDrivers")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableDictionary<string, JsDriverDefinition>? JsDrivers
    {
        get => _jsDrivers;
        private set => SetProperty(ref _jsDrivers, value is { Count: > 0 } ? value : null);
    }

    public JsDriverDefinition? GetJsDriver(ManagedProperty property) => JsDrivers?.GetValueOrDefault(property.JsonName);

    internal void ReplaceJsDrivers(ImmutableDictionary<string, JsDriverDefinition>? drivers) => JsDrivers = drivers;

    public void SetJsDriver(ManagedProperty property, JsDriverDefinition? definition)
    {
        if (!property.OwnerType.IsInstanceOfType(this))
        {
            throw new ArgumentException("此属性不属于当前对象。", nameof(property));
        }

        JsDrivers = definition == null
            ? JsDrivers?.Remove(property.JsonName)
            : (JsDrivers ?? ImmutableDictionary<string, JsDriverDefinition>.Empty).SetItem(property.JsonName, definition);
    }

    protected ManagedBaseValues GetBaseValues() => _baseValues ??= CreateBaseValues();

    protected virtual ManagedBaseValues CreateBaseValues() => new();

    public T GetBaseValue<T>(ManagedProperty<T> property) => property.GetStorage(this).BaseValue;

    public bool HasTemporaryValue(ManagedProperty property) => property.HasTemporaryValue(this);

    public void SetBaseValue<T>(ManagedProperty<T> property, T value)
    {
        ref var storage = ref property.GetStorage(this);
        value = property.Normalize(value);
        var previous = storage.BaseValue;
        if (EqualityComparer<T>.Default.Equals(previous, value))
        {
            return;
        }

        var visible = storage.Temporary == null;
        if (visible)
        {
            OnPropertyChanging(property.Name);
        }

        storage.BaseValue = value;
        if (visible)
        {
            NotifyEffectiveChange(property, temporary: false);
        }

        _baseValues?.NotifyChange(property);
        BaseValueChanged?.Invoke(this, new BaseValueChangedEventArgs(property, previous, value));
    }

    public void SetTemporaryValue<T>(ManagedProperty<T> property, T value) =>
        SetTemporaryValue(property, value, null);

    void ITemporaryValueTarget.SetTemporaryValue<T>(ManagedProperty<T> property, T value, object? writer) =>
        SetTemporaryValue(property, value, writer);

    private void SetTemporaryValue<T>(ManagedProperty<T> property, T value, object? writer)
    {
        ref var storage = ref property.GetStorage(this);
        value = property.Normalize(value);
        var changed = !EqualityComparer<T>.Default.Equals(storage.Value, value);
        if (changed)
        {
            OnPropertyChanging(property.Name);
        }

        // 即使当前值相同，也要遮盖此后对基础值的修改。
        if (storage.Temporary == null)
        {
            storage.Temporary = new TemporaryValue<T>(value, writer);
            _temporaryCount++;
            TemporaryValuePresenceChanged?.Invoke(property);
        }
        else
        {
            storage.Temporary.Value = value;
            storage.Temporary.Writer = writer;
        }

        if (changed)
        {
            NotifyEffectiveChange(property, temporary: true);
        }
    }

    public void ClearTemporaryValue<T>(ManagedProperty<T> property) => ClearTemporaryValue(property, null);

    void ITemporaryValueTarget.ClearTemporaryValue<T>(ManagedProperty<T> property, object? writer) =>
        ClearTemporaryValue(property, writer);

    private void ClearTemporaryValue<T>(ManagedProperty<T> property, object? writer)
    {
        ref var storage = ref property.GetStorage(this);
        if (storage.Temporary == null || writer != null && !ReferenceEquals(storage.Temporary.Writer, writer))
        {
            return;
        }

        var changed = !EqualityComparer<T>.Default.Equals(storage.Value, storage.BaseValue);
        if (changed)
        {
            OnPropertyChanging(property.Name);
        }

        storage.Temporary = null;
        _temporaryCount--;
        TemporaryValuePresenceChanged?.Invoke(property);
        if (changed)
        {
            NotifyEffectiveChange(property, temporary: true);
        }
    }

    private void NotifyEffectiveChange(ManagedProperty property, bool temporary)
    {
        OnPropertyChanged(temporary ? property.TemporaryChange : property.EffectiveChange);
        foreach (var dependent in property.DependentProperties)
        {
            OnPropertyChanged(new ManagedPropertyChangedEventArgs(dependent, temporary));
        }
    }
}

public class ManagedBaseValues : ObservableObject
{
    internal void NotifyChange(ManagedProperty property)
    {
        OnPropertyChanged(property.Name);
        foreach (var dependent in property.DependentProperties)
        {
            OnPropertyChanged(dependent);
        }
    }
}
