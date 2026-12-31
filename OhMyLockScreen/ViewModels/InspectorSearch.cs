using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Abstractions.Models.FeatureHost;
using OhMyLockScreen.Shared.Controls.Editing;
using OhMyLockScreen.Shared.Controls.Scene;
using OhMyLockScreen.Shared.Models.FeatureHost;
using OhMyLockScreen.Shared.Models.Scene;
using OhMyLockScreen.Shared.Services.FeatureHost;

namespace OhMyLockScreen.ViewModels;

internal sealed class InspectorSearch(PropertySearchIndex index, FeatureRegistryService features, Type layerEditor)
{
    internal IEnumerable<FeatureRegisterInfo> AvailableFeatures(IFeatureContainer model)
    {
        var target = model switch
        {
            ComponentSettings => typeof(ComponentPresenter),
            LayerSettings => typeof(LayerPresenter),
            _ => typeof(ScenePresenter)
        };
        return features.Registered.Where(info => info.CanAttach(target, model)
            && model.Features.All(feature => feature.Id != info.Id));
    }

    internal FeatureInfo? AddFeature(IFeatureContainer model, FeatureRegisterInfo info)
    {
        if (!AvailableFeatures(model).Contains(info)) return null;

        var feature = new FeatureInfo { Id = info.Id };
        if (info.ClientSettingsType != null)
            feature.GetSettingsOrCreate(info.ClientSettingsType);

        model.Features.Add(feature);
        return feature;
    }

    internal InspectorSearchResult[] Find(IFeatureContainer model, IEnumerable<InspectorSection> sections, string query)
    {
        query = query.Trim();
        if (query.Length == 0) return [];

        List<InspectorSearchResult> results = [];
        foreach (var section in sections)
        {
            if (!ReferenceEquals(section.Model, model)) continue;
            var editor = section.Editor?.GetType();
            if (section.Feature == null && model is LayerSettings) editor = layerEditor;
            if (editor == null) continue;
            Match(section.Title, editor, section.Settings?.GetType(), section, null);
        }

        foreach (var info in AvailableFeatures(model))
        {
            if (info.SettingsType != null)
                Match(info.Name, info.SettingsType, info.ClientSettingsType, null, info);
        }

        return results.OrderBy(result => result.Rank).ToArray();

        void Match(string title, Type editor, Type? settingsType, InspectorSection? section, FeatureRegisterInfo? available)
        {
            var entries = index.GetEntries(editor, settingsType);
            foreach (var entry in entries)
            {
                var position = entry.Name.IndexOf(query, StringComparison.OrdinalIgnoreCase);
                var rank = position switch
                {
                    0 when query.Length == entry.Name.Length => 0,
                    0 => 1,
                    > 0 => 2,
                    _ when entry.Description?.Contains(query, StringComparison.OrdinalIgnoreCase) == true => 3,
                    _ when entry.Keywords?.Contains(query, StringComparison.OrdinalIgnoreCase) == true => 4,
                    _ => -1
                };
                if (rank < 0) continue;

                var hint = index.GetHint(entry, section?.Settings);
                results.Add(new InspectorSearchResult(model, section, available, entries, entry, rank, title, query, hint));
            }
        }
    }
}

public sealed class InspectorSearchResult
{
    internal InspectorSearchResult(IFeatureContainer model, InspectorSection? section, FeatureRegisterInfo? available,
        IReadOnlyList<PropertySearchEntry> entries, PropertySearchEntry entry, int rank, string title, string query,
        string? hint)
    {
        Model = model;
        Feature = section?.Feature;
        Settings = section?.Settings;
        Available = available;
        Entries = entries;
        Entry = entry;
        Rank = rank;
        IsDisabled = section is { IsFeatureEnabled: false } ||
            Settings is IManagedObject source && entry.Field is { Enabled: { } condition } field &&
            !field.Matches(source, condition);
        Name = new InspectorMatchText(entry.Name, query);
        var description = entry.Description;
        var detail = string.IsNullOrWhiteSpace(description) ? title :
            title == entry.Name ? description : $"{title} · {description}";
        Detail = new InspectorMatchText(detail, query);
        Hint = hint ?? "";
        var label = CanAdd ? $"添加{title}并定位到{entry.Name}" :
            title == entry.Name ? title : $"{title}，{entry.Name}";
        AutomationName = label + (IsDisabled ? "，已禁用" : "") + (HasHint ? $"，{Hint}" : "");
    }

    // InspectorSection 会换绑，提交搜索结果时要核对搜索时的实例。
    internal IFeatureContainer Model { get; }
    internal FeatureInfo? Feature { get; }
    internal object? Settings { get; }
    internal FeatureRegisterInfo? Available { get; }
    internal IReadOnlyList<PropertySearchEntry> Entries { get; }
    internal PropertySearchEntry Entry { get; }
    internal int Rank { get; }
    public InspectorMatchText Name { get; }
    public InspectorMatchText Detail { get; }
    public string Hint { get; }
    public bool HasHint => Hint.Length > 0;
    public bool CanAdd => Available != null;
    public bool IsDisabled { get; }
    public string AutomationName { get; }

    public override string ToString() => Entry.Name;
}

public sealed class InspectorMatchText
{
    internal InspectorMatchText(string text, string query)
    {
        var start = text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        Before = start < 0 ? text : text[..start];
        Match = start < 0 ? "" : text.Substring(start, query.Length);
        After = start < 0 ? "" : text[(start + query.Length)..];
    }

    public string Before { get; }
    public string Match { get; }
    public string After { get; }
}
