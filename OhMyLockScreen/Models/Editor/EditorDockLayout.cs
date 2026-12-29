using OhMyLockScreen.Shared.Attributes;
using OhMyLockScreen.Shared.Models.Editor;

namespace OhMyLockScreen.Models.Editor;

public sealed record EditorDockItem
{
    public string Id { get; init; } = "";
    public EditorDockGroup Group { get; set; }
    public bool IsVisible { get; set; } = true;
    public bool IsPinned { get; set; } = true;
    public bool IsOpen { get; set; }
}

public sealed class EditorDockLayout
{
    public const double DefaultWidth = 325;
    public const double DefaultHeight = 256;
    public const double MinimumWidth = 256;
    public const double MinimumHeight = 120;

    public double LeftWidth { get; set; } = DefaultWidth;
    public double RightWidth { get; set; } = DefaultWidth;
    public double BottomHeight { get; set; } = DefaultHeight;
    public double LeftRatio { get; set; } = 0.5;
    public double RightRatio { get; set; } = 0.5;
    public double BottomRatio { get; set; } = 0.5;
    public List<EditorDockItem> Items { get; set; } = [];

    public EditorDockLayout Snapshot() => new()
    {
        LeftWidth = LeftWidth,
        RightWidth = RightWidth,
        BottomHeight = BottomHeight,
        LeftRatio = LeftRatio,
        RightRatio = RightRatio,
        BottomRatio = BottomRatio,
        Items = Items?.OfType<EditorDockItem>().Select(item => item with { }).ToList() ?? []
    };

    public void Restore(IEnumerable<EditorPanelRegistration> registrations)
    {
        LeftWidth = ValidSize(LeftWidth, MinimumWidth, DefaultWidth);
        RightWidth = ValidSize(RightWidth, MinimumWidth, DefaultWidth);
        BottomHeight = ValidSize(BottomHeight, MinimumHeight, DefaultHeight);
        LeftRatio = ValidRatio(LeftRatio);
        RightRatio = ValidRatio(RightRatio);
        BottomRatio = ValidRatio(BottomRatio);

        var panels = registrations.ToDictionary(panel => panel.Info.Id, StringComparer.Ordinal);
        var opened = new HashSet<EditorDockGroup>();
        var known = new HashSet<string>(StringComparer.Ordinal);
        Items ??= [];
        Items.RemoveAll(item => item == null || string.IsNullOrWhiteSpace(item.Id) || !known.Add(item.Id));
        foreach (var item in Items)
        {
            // 暂时禁用的插件保留原位，但不占用当前可见面板的组。
            if (!panels.TryGetValue(item.Id, out var panel))
            {
                continue;
            }

            if (!Enum.IsDefined(item.Group))
            {
                item.Group = panel.Info.Group;
            }

            item.IsOpen = item.IsVisible && item.IsOpen && opened.Add(item.Group);
        }

        foreach (var panel in panels.Values)
        {
            var info = panel.Info;
            if (known.Add(info.Id))
            {
                Items.Add(new EditorDockItem
                {
                    Id = info.Id,
                    Group = info.Group,
                    IsOpen = info.OpenByDefault && opened.Add(info.Group)
                });
            }
        }
    }

    private static double ValidSize(double value, double minimum, double fallback) =>
        double.IsFinite(value) && value >= minimum ? Math.Min(value, 32768) : fallback;

    private static double ValidRatio(double value) => value is > 0 and < 1 ? value : 0.5;

    public EditorDockItem? Find(string id) => Items.Find(item => item.Id == id);

    public void Show(string id)
    {
        if (Find(id) is not { } target)
        {
            return;
        }

        target.IsVisible = true;
        foreach (var item in Items.Where(item => item.Group == target.Group))
        {
            item.IsOpen = item == target;
        }
    }

    public void Toggle(string id)
    {
        if (Find(id) is { IsOpen: true } item)
        {
            item.IsOpen = false;
        }
        else
        {
            Show(id);
        }
    }

    public void Remove(string id)
    {
        if (Find(id) is { } item)
        {
            item.IsOpen = false;
            item.IsVisible = false;
        }
    }

    public void SetPinned(string id, bool pinned)
    {
        if (Find(id) is { } item)
        {
            item.IsPinned = pinned;
        }
    }

    public void Move(string id, EditorDockGroup group, int index = -1)
    {
        if (Find(id) is not { } item || !Enum.IsDefined(group))
        {
            return;
        }

        Items.Remove(item);
        item.Group = group;
        var before = index < 0 ? null : Items.Where(other => other.Group == group && other.IsVisible).ElementAtOrDefault(index);
        Items.Insert(before == null ? Items.Count : Items.IndexOf(before), item);
        Show(id);
    }
}
