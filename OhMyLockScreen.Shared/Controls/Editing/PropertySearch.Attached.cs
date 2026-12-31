using Windows.UI.Xaml;

namespace OhMyLockScreen.Shared.Controls.Editing;

public static partial class PropertySearch
{
    /// <summary>标记专用设置入口对应的定位区域。标准属性行默认使用属性名。</summary>
    public static readonly DependencyProperty KeyProperty = DependencyProperty.RegisterAttached(
        "Key", typeof(string), typeof(PropertySearch), new PropertyMetadata(null));

    public static string? GetKey(DependencyObject target) => (string?)target.GetValue(KeyProperty);
    public static void SetKey(DependencyObject target, string? value) => target.SetValue(KeyProperty, value);
}
