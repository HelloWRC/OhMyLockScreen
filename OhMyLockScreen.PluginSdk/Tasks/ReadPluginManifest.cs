using System.Text.RegularExpressions;
using Microsoft.Build.Framework;
using YamlDotNet.RepresentationModel;

namespace OhMyLockScreen.PluginSdk.Tasks;

public sealed class ReadPluginManifest : Microsoft.Build.Utilities.Task
{
    [Required]
    public string Manifest { get; set; } = "";

    [Required]
    public string AssemblyFile { get; set; } = "";

    [Output]
    public string Id { get; private set; } = "";

    [Output]
    public string FutariNoAssembly { get; private set; } = "";

    public override bool Execute()
    {
        try
        {
            using var reader = File.OpenText(Manifest);
            var yaml = new YamlStream();
            yaml.Load(reader);
            if (yaml.Documents.Count != 1 || yaml.Documents[0].RootNode is not YamlMappingNode root)
            {
                throw new InvalidDataException("插件清单应当包含一个 YAML 对象。");
            }

            string Field(string name) => root.Children.TryGetValue(new YamlScalarNode(name), out var value)
                ? (value as YamlScalarNode)?.Value ?? throw new InvalidDataException($"清单字段 {name} 应为字符串。")
                : "";

            Id = Field("id");
            if (Id.Length > 128 || !Regex.IsMatch(Id, @"\A[a-z][a-zA-Z0-9]*(?:[.-][a-zA-Z0-9]+)*\z")
                || Regex.IsMatch(Id, @"\A(?:con|aux|nul|prn|com[1-9]|lpt[1-9])(?:\.|\z)",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            {
                throw new InvalidDataException("插件 ID 必须以小写英文字母开头，后续可使用大小写英文字母和数字，以点或连字符分隔，例如 dev.Example.Clock。");
            }

            if (string.IsNullOrWhiteSpace(Field("name")) || !Version.TryParse(Field("version"), out _)
                || !Version.TryParse(Field("apiVersion"), out _))
            {
                throw new InvalidDataException("请检查清单中的 name、version 和 apiVersion。");
            }

            if (!string.Equals(Field("entranceAssembly"), AssemblyFile, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"清单中的 entranceAssembly 应为 {AssemblyFile}。");
            }

            FutariNoAssembly = Field("futarinoAssemblyEntrance");
            return true;
        }
        catch (Exception exception)
        {
            Log.LogError($"读取 {Manifest} 失败。{exception.Message}");
            return false;
        }
    }
}
