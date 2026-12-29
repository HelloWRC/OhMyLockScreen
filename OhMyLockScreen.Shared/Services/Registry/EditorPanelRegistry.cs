using OhMyLockScreen.Shared.Models.Editor;

namespace OhMyLockScreen.Shared.Services.Registry;

public sealed class EditorPanelRegistry(IEnumerable<EditorPanelRegistration> panels)
{
    public IReadOnlyList<EditorPanelRegistration> Panels { get; } = Array.AsReadOnly(panels.ToArray());

    public EditorPanelRegistration? Find(string id) => Panels.FirstOrDefault(panel => panel.Info.Id == id);
}
