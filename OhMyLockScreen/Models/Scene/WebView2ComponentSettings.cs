using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Attributes.Schema;
using OhMyLockScreen.Shared.Attributes.Serialization;
using Windows.UI.Xaml.Data;

namespace OhMyLockScreen.Models.Scene;

[AutoJsonTypeName("omls.webView2")]
[Bindable]
public partial class WebView2ComponentSettings : ObservableObject, IComponentSettings
{
    [ObservableProperty]
    [property: SchemaAnnotation("目标网页地址；仅接受 http:// 或 https:// 绝对 URI。", Format = "uri")]
    private string _uri = "";

    [ObservableProperty]
    [property: SchemaAnnotation("默认 false 禁用指针与键盘输入以免阻挡锁屏滑动/点击解锁；开启后仅在全屏预览与锁屏运行态生效，编辑器画布始终屏蔽网页输入。")]
    private bool _allowInteraction;

    internal static System.Uri? ParseAddress(string? address)
    {
        return System.Uri.TryCreate(address?.Trim(), UriKind.Absolute, out var uri)
            && !string.IsNullOrEmpty(uri.Host)
            && (uri.Scheme == System.Uri.UriSchemeHttp || uri.Scheme == System.Uri.UriSchemeHttps)
            ? uri
            : null;
    }
}
