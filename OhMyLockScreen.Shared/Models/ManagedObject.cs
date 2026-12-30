using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Core.Properties;

namespace OhMyLockScreen.Shared.Models;

public abstract class ManagedObject : ObservableObject, IManagedObject, ITemporaryValueTarget
{
    private ManagedBaseValues? _baseValues;
    private int _temporaryCount;

    public event EventHandler<BaseValueChangedEventArgs>? BaseValueChanged;
    internal event Action<ManagedProperty>? TemporaryValuePresenceChanged;

    [JsonIgnore]
    public bool HasTemporaryValues => _temporaryCount != 0;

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

    public void SetTemporaryValue<T>(ManagedProperty<T> property, T value)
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
            storage.Temporary = new StrongBox<T>(value);
            _temporaryCount++;
            TemporaryValuePresenceChanged?.Invoke(property);
        }
        else
        {
            storage.Temporary.Value = value;
        }

        if (changed)
        {
            NotifyEffectiveChange(property, temporary: true);
        }
    }

    public void ClearTemporaryValue<T>(ManagedProperty<T> property)
    {
        ref var storage = ref property.GetStorage(this);
        if (storage.Temporary == null)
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
