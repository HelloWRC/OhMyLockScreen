using Windows.UI.Xaml;
using Windows.UI.Xaml.Markup;

namespace OhMyLockScreen;

public sealed partial class App : IXamlMetadataProvider
{
    public static Func<IXamlMetadataProvider> MetadataFactory { private get; set; } = null!;
    private readonly IXamlMetadataProvider _metadata = MetadataFactory();

    public IXamlType GetXamlType(Type type) => _metadata.GetXamlType(type);
    public IXamlType GetXamlType(string fullName) => _metadata.GetXamlType(fullName);
    public XmlnsDefinition[] GetXmlnsDefinitions() => _metadata.GetXmlnsDefinitions();

    private void InitializeComponent()
    {
        Resources = new ResourceDictionary
        {
            Source = new Uri("ms-appx:///OhMyLockScreen/ApplicationResources.xaml")
        };
    }
}
