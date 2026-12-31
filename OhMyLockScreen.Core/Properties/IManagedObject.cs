using System.ComponentModel;

namespace OhMyLockScreen.Core.Properties;

public interface IManagedObject : INotifyPropertyChanged
{
    bool HasTemporaryValues { get; }
    event EventHandler<BaseValueChangedEventArgs>? BaseValueChanged;
}

// 让从元数据取得的描述符复用强类型覆盖路径，无需反射调用或改动插件接口。
internal interface ITemporaryValueTarget
{
    void SetTemporaryValue<T>(ManagedProperty<T> property, T value, object? writer);
    void ClearTemporaryValue<T>(ManagedProperty<T> property, object? writer);
}

internal sealed class ManagedPropertyChangedEventArgs(string name, bool temporary) : PropertyChangedEventArgs(name)
{
    public bool IsTemporary { get; } = temporary;
}

public sealed class BaseValueChangedEventArgs(ManagedProperty property, object? oldValue, object? newValue) : EventArgs
{
    public ManagedProperty Property { get; } = property;
    public object? OldValue { get; } = oldValue;
    public object? NewValue { get; } = newValue;
}
