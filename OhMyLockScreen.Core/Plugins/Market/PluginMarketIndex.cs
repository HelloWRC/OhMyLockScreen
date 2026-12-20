using System.Text.Json;

namespace OhMyLockScreen.Core.Plugins.Market;

public sealed record PluginSource(string Url, string? Mirror = null);

public sealed record MarketPlugin(
    PluginManifest Manifest,
    PluginSource Source,
    Uri DownloadUrl,
    string Checksum,
    Uri? Icon,
    Uri? Readme,
    long DownloadCount,
    long StarsCount)
{
    public string? ApiIncompatibilityReason => Manifest.GetApiIncompatibilityReason();
    public bool IsApiCompatible => ApiIncompatibilityReason == null;

    public bool IsUpdateFor(PluginManifest installed) =>
        IsApiCompatible &&
        string.Equals(installed.Id, Manifest.Id, StringComparison.OrdinalIgnoreCase) &&
        Version.TryParse(installed.Version, out var current) &&
        Version.TryParse(Manifest.Version, out var available) && available > current;
}

public sealed class PluginMarketIndex
{
    public Dictionary<string, MarketPlugin> Plugins { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<PluginSource, string[]> Mirrors { get; } = [];
    public List<string> Errors { get; } = [];

    // The first source wins both for display and installation.
    internal void Merge(PluginSource source, Dictionary<string, string> mirrors, IEnumerable<MarketPlugin> plugins)
    {
        Mirrors[source] = mirrors.Keys.ToArray();
        foreach (var entry in plugins)
        {
            Plugins.TryAdd(entry.Manifest.Id, entry);
        }
    }

    public IReadOnlyList<PluginManifest> ResolveInstallPlan(
        IEnumerable<PluginManifest> requested, IEnumerable<PluginManifest> installed)
    {
        var roots = requested.ToArray();
        var selected = new Dictionary<string, PluginManifest>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots)
        {
            if (!selected.TryAdd(root.Id, root))
            {
                throw new InvalidDataException($"同一批次中有多个 {root.Id}，请只保留一个版本。");
            }
        }

        var available = installed.ToDictionary(item => item.Id, StringComparer.OrdinalIgnoreCase);
        var result = new List<PluginManifest>();
        var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var completed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots)
        {
            Visit(root);
        }

        return result;

        void Visit(PluginManifest item)
        {
            if (completed.Contains(item.Id)) return;
            item.Validate();
            if (!visiting.Add(item.Id))
            {
                throw new InvalidDataException($"插件 {item.Id} 存在循环依赖。");
            }

            if (visiting.Count > 128)
            {
                throw new InvalidDataException("插件的依赖层级过多。");
            }

            foreach (var dependency in item.Dependencies.Where(d => d.IsRequired))
            {
                if (!selected.TryGetValue(dependency.Id, out var candidate))
                {
                    if (available.TryGetValue(dependency.Id, out var local) && local.GetApiIncompatibilityReason() == null &&
                        MeetsVersion(local, dependency))
                    {
                        continue;
                    }

                    if (!Plugins.TryGetValue(dependency.Id, out var remote))
                    {
                        throw new InvalidDataException($"{item.Name} 需要 {dependency.Id}。请先安装该插件，或添加包含它的插件源。");
                    }

                    selected.Add(dependency.Id, candidate = remote.Manifest);
                }

                if (!MeetsVersion(candidate, dependency))
                {
                    throw new InvalidDataException($"{item.Name} 需要 {dependency.Id} {dependency.Version} 或更高版本。");
                }

                Visit(candidate);
            }

            visiting.Remove(item.Id);
            completed.Add(item.Id);
            result.Add(item);
        }
    }

    private static bool MeetsVersion(PluginManifest candidate, PluginDependency dependency) =>
        Version.TryParse(candidate.Version, out var installed) &&
        (string.IsNullOrWhiteSpace(dependency.Version) || installed >= Version.Parse(dependency.Version));
}

internal sealed class PluginIndexDocument
{
    public Dictionary<string, string> DownloadMirrors { get; init; } = [];
    public JsonElement Plugins { get; init; }
}

internal sealed class PluginIndexItem
{
    public PluginManifest? Manifest { get; init; }
    public string DownloadUrl { get; init; } = "";
    public string DownloadSha256 { get; init; } = "";
    public string DownloadMd5 { get; init; } = "";
    public string RealIconPath { get; init; } = "";
    public long DownloadCount { get; init; }
    public long StarsCount { get; init; }
}
