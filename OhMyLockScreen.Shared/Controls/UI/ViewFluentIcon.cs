using FluentIcons.Common;
using FluentIcons.Uwp;
using Windows.UI.Xaml.Media;

namespace OhMyLockScreen.Shared.Controls.UI;

public sealed class ViewFluentIcon : FluentIcon
{
    private ViewIconFont _font;

    protected override FontFamily IconFont => _font.Get(IconSize, IconVariant);
}

public sealed class ViewFluentIconSource : FluentIconSource
{
    private ViewIconFont _font;

    protected override FontFamily IconFont => _font.Get(IconSize, IconVariant);
}

// FluentIcons 的进程级缓存会在原视图关闭后继续返回已经释放的 FontFamily。
internal struct ViewIconFont
{
    private int _size;
    private FontFamily? _font;

    internal FontFamily Get(IconSize iconSize, IconVariant variant)
    {
        var size = iconSize == IconSize.Resizable ? (variant == IconVariant.Light ? 32 : 20) : (int)iconSize;
        if (_font == null || _size != size)
        {
            _font = new FontFamily($"ms-appx:///FluentIcons.Uwp/Assets/FluentSystemIcons-Size{size}.otf#Fluent System Icons Size{size}");
            _size = size;
        }

        return _font;
    }
}
