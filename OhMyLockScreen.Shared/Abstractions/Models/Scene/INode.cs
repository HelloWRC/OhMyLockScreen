using System.ComponentModel;

namespace OhMyLockScreen.Shared.Abstractions.Models.Scene;

/// <summary>
/// 表示场景树中的一个节点
/// </summary>
public interface INode : INotifyPropertyChanged
{
    public Guid NodeId
    {
        get;
        set;
    }

    public IEnumerable<INode> EnumerateChildren() => [];
}
