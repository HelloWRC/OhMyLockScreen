using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace OhMyLockScreen.Shared.Abstractions.Controls;

public abstract class EditorPanelPageBase : Page
{
    /// <summary>宿主在页面构造完成、第一次加载前提供。同一场景编辑会话内保持不变。</summary>
    public IEditorContext Context { get; internal set; } = null!;

    public static readonly DependencyProperty HeaderProperty = DependencyProperty.Register(
        nameof(Header), typeof(object), typeof(EditorPanelPageBase), new PropertyMetadata(null));

    /// <summary>可绑定文本或标题控件。未设置时显示注册名。</summary>
    public object? Header
    {
        get => GetValue(HeaderProperty);
        set => SetValue(HeaderProperty, value);
    }

    public static readonly DependencyProperty HeaderActionsProperty = DependencyProperty.Register(
        nameof(HeaderActions), typeof(object), typeof(EditorPanelPageBase), new PropertyMetadata(null));

    /// <summary>标题栏右侧的按钮或按钮组。</summary>
    public object? HeaderActions
    {
        get => GetValue(HeaderActionsProperty);
        set => SetValue(HeaderActionsProperty, value);
    }

    public IList<MenuFlyoutItemBase> MenuItems { get; } = new List<MenuFlyoutItemBase>();
}
