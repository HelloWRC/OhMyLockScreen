using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Controls.Scene;
using Windows.UI.Xaml;

namespace OhMyLockScreen.Shared.Abstractions.Controls.Scene;

/// <summary>组件控件基类。设置在构造完成后、加入视觉树前由组件服务注入。</summary>
public abstract class ComponentBase : ControlWithSettingsBase
{
    public static readonly DependencyProperty BlobUriConverterProperty = DependencyProperty.Register(
        nameof(BlobUriConverter), typeof(SceneBlobUriConverter), typeof(ComponentBase),
        new PropertyMetadata(null, OnBlobUriConverterPropertyChanged));

    public SceneBlobUriConverter? BlobUriConverter
    {
        get => (SceneBlobUriConverter?)GetValue(BlobUriConverterProperty);
        internal set => SetValue(BlobUriConverterProperty, value);
    }

    /// <summary>组件节点在场景中的唯一标识。</summary>
    public Guid ComponentNodeId { get; internal set; }

    private static void OnBlobUriConverterPropertyChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var component = (ComponentBase)sender;
        component.OnPropertyChanged(nameof(BlobUriConverter));
        component.OnBlobUriConverterChanged();
    }

    protected virtual void OnBlobUriConverterChanged()
    {
    }

    /// <summary>组件在真实场景中的隐藏意图，与编辑占位内容的可见性无关。</summary>
    public static readonly DependencyProperty IsHiddenAtRuntimeProperty = DependencyProperty.Register(
        nameof(IsHiddenAtRuntime), typeof(bool), typeof(ComponentBase), new PropertyMetadata(false));

    public bool IsHiddenAtRuntime
    {
        get => GetValue(IsHiddenAtRuntimeProperty) is true;
        protected set => SetValue(IsHiddenAtRuntimeProperty, value);
    }

    public static readonly DependencyProperty IsEditingProperty = DependencyProperty.Register(
        nameof(IsEditing), typeof(bool), typeof(ComponentBase), new PropertyMetadata(false, OnEditingChanged));

    public bool IsEditing
    {
        get => GetValue(IsEditingProperty) is true;
        set => SetValue(IsEditingProperty, value);
    }

    private static void OnEditingChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var component = (ComponentBase)sender;
        component.OnPropertyChanged(nameof(IsEditing));
        component.OnIsEditingChanged();
    }

    protected virtual void OnIsEditingChanged()
    {
    }
}

/// <summary>提供强类型自定义设置的组件基类。</summary>
public abstract class ComponentBase<TSettings> : ComponentBase
    where TSettings : class, IComponentSettings, new()
{
    public TSettings Settings => SettingsInternal as TSettings
        ?? throw new InvalidOperationException("组件设置尚未初始化。");
}
