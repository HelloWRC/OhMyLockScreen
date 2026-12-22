// GPLv3 第 7 条的独立插件链接例外见仓库根目录 LICENSING.md。
using Windows.UI.Xaml.Markup;

namespace OhMyLockScreen.PluginXamlBridge;

// UWP 的 XAML 编译器会将静态引用库中公开的提供者写入宿主的 OtherProviders。
public sealed class PluginMetadataProvider : IXamlMetadataProvider
{
    internal static volatile IXamlMetadataProvider[] Providers = [];

    public IXamlType? GetXamlType(Type type)
    {
        foreach (var provider in Providers)
        {
            if (provider.GetXamlType(type) is { } result)
            {
                return result;
            }
        }

        return null;
    }

    public IXamlType? GetXamlType(string fullName)
    {
        foreach (var provider in Providers)
        {
            if (provider.GetXamlType(fullName) is { } result)
            {
                return result;
            }
        }

        return null;
    }

    public XmlnsDefinition[] GetXmlnsDefinitions() =>
        Providers.SelectMany(provider => provider.GetXmlnsDefinitions() ?? []).ToArray();
}
