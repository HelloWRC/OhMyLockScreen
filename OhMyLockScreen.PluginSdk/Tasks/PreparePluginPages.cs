using System.Xml;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

namespace OhMyLockScreen.PluginSdk.Tasks;

public sealed class PreparePluginPages : Microsoft.Build.Utilities.Task
{
    public ITaskItem[] Pages { get; set; } = [];

    [Required]
    public string PluginId { get; set; } = "";

    [Required]
    public string AssemblyName { get; set; } = "";

    [Required]
    public string OutputRoot { get; set; } = "";

    [Output]
    public ITaskItem[] PreparedPages { get; private set; } = [];

    public override bool Execute()
    {
        try
        {
            PreparedPages = Pages.Select(PreparePage).ToArray();
            return true;
        }
        catch (Exception exception)
        {
            Log.LogErrorFromException(exception);
            return false;
        }
    }

    private ITaskItem PreparePage(ITaskItem page)
    {
        var document = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
        using (var reader = XmlReader.Create(page.GetMetadata("FullPath")))
        {
            document.Load(reader);
        }

        // 编译器会处理相对 URI。仅改写显式指向本程序集的绝对 URI。
        var prefix = $"ms-appx:///{AssemblyName}/";
        var changed = false;
        foreach (XmlAttribute attribute in document.SelectNodes("//@*"))
        {
            if (attribute.LocalName is "Source" or "UriSource"
                && attribute.Value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                attribute.Value = $"ms-appx://{PluginId}/{AssemblyName}/" + attribute.Value.Substring(prefix.Length);
                changed = true;
            }
        }

        if (!changed)
        {
            return page;
        }

        var relative = page.GetMetadata("Link");
        if (string.IsNullOrEmpty(relative))
        {
            relative = page.ItemSpec;
        }

        var root = Path.GetFullPath(OutputRoot) + Path.DirectorySeparatorChar;
        var output = Path.GetFullPath(Path.Combine(root, relative));
        if (!output.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"请为项目目录外的 XAML 提供相对 Link。{relative}");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(output));
        if (!File.Exists(output) || File.ReadAllText(output) != document.OuterXml)
        {
            File.WriteAllText(output, document.OuterXml);
        }

        var copy = new TaskItem(page) { ItemSpec = output };
        copy.SetMetadata("Link", relative);
        copy.SetMetadata("TargetPath", relative);
        return copy;
    }
}
