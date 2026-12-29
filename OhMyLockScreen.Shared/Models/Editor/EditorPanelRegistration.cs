using OhMyLockScreen.Shared.Attributes;

namespace OhMyLockScreen.Shared.Models.Editor;

public sealed record EditorPanelRegistration(Type PageType, EditorPanelInfoAttribute Info);
