using FluentIcons.Common;

namespace OhMyLockScreen.Shared.Attributes;

public enum EditorDockGroup
{
    LeftTop,
    LeftBottom,
    RightTop,
    RightBottom,
    BottomLeft,
    BottomRight
}

/// <summary>Id 用于恢复用户的布局，更新面板名称、图标或默认位置时应保持不变。</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class EditorPanelInfoAttribute(
    string id, string name, Icon icon, EditorDockGroup group, bool openByDefault = false) : Attribute
{
    public string Id { get; } = id;
    public string Name { get; } = name;
    public Icon Icon { get; } = icon;
    public EditorDockGroup Group { get; } = group;
    public bool OpenByDefault { get; } = openByDefault;
}
