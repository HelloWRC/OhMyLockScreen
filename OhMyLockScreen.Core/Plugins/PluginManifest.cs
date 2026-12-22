// SPDX-License-Identifier: LGPL-3.0-only
// Adapted from ClassIsland PluginManifest, LGPL-3.0.
using System.Text;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace OhMyLockScreen.Core.Plugins;

public sealed class PluginDependency
{
    public string Id { get; set; } = "";
    public string Version { get; set; } = "";
    public bool IsRequired { get; set; } = true;
}

public sealed partial class PluginManifest
{
    public const string CurrentApiVersion = "1.0.0.0";
    public const string FileName = "manifest.yml";
    private const int MaximumBytes = 128 * 1024;
    private static readonly System.Version SupportedApi = System.Version.Parse(CurrentApiVersion);

    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Author { get; set; } = "";
    public string Url { get; set; } = "";
    public string Icon { get; set; } = "icon.png";
    public string Readme { get; set; } = "README.md";
    public string License { get; set; } = "";
    public string Version { get; set; } = "";
    public string ApiVersion { get; set; } = "";
    public string EntranceAssembly { get; set; } = "";
    public string FutarinoAssemblyEntrance { get; set; } = "";
    public List<PluginDependency> Dependencies { get; set; } = [];

    [GeneratedRegex(@"\A[a-z][a-zA-Z0-9]*(?:[.-][a-zA-Z0-9]+)*\z", RegexOptions.NonBacktracking)]
    private static partial Regex IdPattern();

    public static bool IsValidId(string? id) =>
        id is { Length: > 0 and <= 128 } && IdPattern().IsMatch(id) && !PluginFiles.IsDeviceName(id);

    internal static string LogId(string? id) => IsValidId(id) ? id! : "<无效>";

    internal string? GetApiIncompatibilityReason()
    {
        if (!System.Version.TryParse(ApiVersion, out var api))
        {
            return $"插件没有声明有效的 API 版本，无法确认与当前 API {SupportedApi} 的兼容性。";
        }
        if (api.Major != SupportedApi.Major)
        {
            return $"插件需要 API {api}，与当前应用支持的 API {SupportedApi} 主版本不同。";
        }
        return api > SupportedApi
            ? $"插件需要 API {api}，高于当前应用支持的 API {SupportedApi}。"
            : null;
    }

    public void Validate()
    {
        ValidateMetadata();
        if (GetApiIncompatibilityReason() is { } reason)
        {
            throw new InvalidDataException($"{Id} 无法安装。{reason}");
        }
    }

    internal void ValidateMetadata()
    {
        if (!IsValidId(Id) || string.IsNullOrWhiteSpace(Name) || Name.Length > 256 || Name.Any(char.IsControl))
        {
            throw new InvalidDataException("插件标识或名称无效。");
        }

        if (!System.Version.TryParse(Version, out _) || !System.Version.TryParse(ApiVersion, out _))
        {
            throw new InvalidDataException("插件版本或 API 版本缺失或格式无效。");
        }

        ValidateEntrance(EntranceAssembly);
        if (!string.IsNullOrEmpty(FutarinoAssemblyEntrance))
        {
            ValidateEntrance(FutarinoAssemblyEntrance);
        }

        var ids = new HashSet<string>(StringComparer.Ordinal) { Id };
        if (Dependencies == null || Dependencies.Count > 256 || Dependencies.Any(d =>
                d == null || !IsValidId(d.Id) || !ids.Add(d.Id) ||
                !string.IsNullOrEmpty(d.Version) && !System.Version.TryParse(d.Version, out _)))
        {
            throw new InvalidDataException("插件依赖标识、版本或依赖关系无效。");
        }
    }

    private static void ValidateEntrance(string path)
    {
        PluginFiles.ValidateRelativePath(path);
        if (!path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("插件入口应指向包内程序集。");
        }
    }

    internal static PluginManifest Read(Stream input)
    {
        var bytes = new byte[MaximumBytes + 1];
        var count = input.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
        if (count > MaximumBytes)
        {
            throw new InvalidDataException("插件清单过大。");
        }

        var yaml = new UTF8Encoding(false, true).GetString(bytes, 0, count).TrimStart('\uFEFF');
        var parser = new Parser(new StringReader(yaml));
        int depth = 0;
        while (parser.MoveNext())
        {
            switch (parser.Current)
            {
                case AnchorAlias:
                case NodeEvent { Tag.IsEmpty: false }:
                    throw new InvalidDataException("插件清单不支持 YAML 别名和显式标签。");
                case MappingStart or SequenceStart:
                    if (++depth > 12)
                    {
                        throw new InvalidDataException("插件清单层级过多。");
                    }
                    break;
                case MappingEnd or SequenceEnd:
                    depth--;
                    break;
            }
        }

        var manifest = new DeserializerBuilder()
            .WithNamingConvention(CamelCaseNamingConvention.Instance)
            .WithDuplicateKeyChecking()
            .IgnoreUnmatchedProperties()
            .Build()
            .Deserialize<PluginManifest>(yaml) ?? throw new InvalidDataException("插件清单为空。");
        manifest.Validate();
        return manifest;
    }
}
