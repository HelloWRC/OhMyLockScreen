using System.ComponentModel;
using OhMyLockScreen.Core.Properties;
using Windows.UI.Xaml.Controls;

namespace OhMyLockScreen.Shared.Controls.Editing;

/// <summary>配置项的绑定生命周期。普通属性值变化不会触发这两个回调。</summary>
public interface IPropertyEditor
{
    void OnPropertyChanging(PropertyEditorContext oldContext);
    void OnPropertyChanged(PropertyEditorContext newContext);
}

// 保留原生控件的隐式样式，只为存在临时弹层的控件适配解绑行为。
internal sealed record PopupEditor(Control Control) : IPropertyEditor
{
    public void OnPropertyChanging(PropertyEditorContext oldContext)
    {
        if (Control is ComboBox combo) combo.IsDropDownOpen = false;
        if (Control is Button button) button.Flyout?.Hide();
    }

    public void OnPropertyChanged(PropertyEditorContext newContext) { }
}

/// <summary>一次绑定的上下文。即使再次选中相同对象，旧上下文也不会重新生效。</summary>
public sealed class PropertyEditorContext
{
    private readonly PropertyEditorValue _value;

    internal PropertyEditorContext(PropertyEditorValue value, CancellationToken cancellationToken)
    {
        Source = value.Source;
        Property = value.Property;
        _value = value;
        CancellationToken = cancellationToken;
    }

    public IManagedObject Source { get; }
    public ManagedProperty Property { get; }
    public CancellationToken CancellationToken { get; }

    public PropertyEditorValue Value
    {
        get
        {
            CancellationToken.ThrowIfCancellationRequested();
            return _value;
        }
    }

    /// <summary>异步操作回到所属 UI 线程后，用启动时捕获的上下文提交结果。</summary>
    public bool TrySetValue(object? value)
    {
        if (CancellationToken.IsCancellationRequested || _value.IsRebinding || !ReferenceEquals(Source, _value.Source))
            return false;
        _value.Value = value;
        return true;
    }
}

/// <summary>强类型配置项控件。UWP XAML 根元素需通过非泛型中间类继承。</summary>
public abstract class PropertyEditorBase<T> : UserControl, IPropertyEditor, INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public PropertyEditorContext? Context { get; private set; }

    public T Value
    {
        get => Context?.Value.Value is T value ? value : default!;
        set => Context?.TrySetValue(value);
    }

    protected virtual void OnPropertyChanging(PropertyEditorContext oldContext) { }
    protected virtual void OnPropertyChanged(PropertyEditorContext newContext) { }

    void IPropertyEditor.OnPropertyChanging(PropertyEditorContext oldContext)
    {
        if (!ReferenceEquals(Context, oldContext)) return;
        oldContext.Value.PropertyChanged -= OnValueChanged;
        try
        {
            OnPropertyChanging(oldContext);
        }
        finally
        {
            Context = null;
        }
    }

    void IPropertyEditor.OnPropertyChanged(PropertyEditorContext newContext)
    {
        if (newContext.Property.ValueType != typeof(T))
            throw new InvalidOperationException($"属性 {newContext.Property.Name} 的类型与编辑器类型 {typeof(T)} 不匹配。");

        Context = newContext;
        newContext.Value.PropertyChanged += OnValueChanged;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Context)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Value)));
        OnPropertyChanged(newContext);
    }

    private void OnValueChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (string.IsNullOrEmpty(args.PropertyName) || args.PropertyName == nameof(PropertyEditorValue.Value))
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Value)));
    }
}
