using OhMyLockScreen.Shared.Models.Editor;

namespace OhMyLockScreen.Shared.Services.Registry;

public sealed class EditorPanelRegistry(IEnumerable<EditorPanelRegistration> panels)
{
    private readonly IReadOnlyList<EditorPanelRegistration> _panels = Array.AsReadOnly(panels.ToArray());

    internal Func<EditorPanelRegistration, bool>? IsAvailable { get; init; }

    public IReadOnlyList<EditorPanelRegistration> Panels =>
        IsAvailable == null ? _panels : _panels.Where(IsAvailable).ToArray();

    public EditorPanelRegistration? Find(string id) =>
        _panels.FirstOrDefault(panel => panel.Info.Id == id && IsAvailable?.Invoke(panel) != false);
}
