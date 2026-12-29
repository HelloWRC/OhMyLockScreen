using System.ComponentModel;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Models.Scene;

namespace OhMyLockScreen.Shared.Abstractions.Controls;

/// <summary>当前场景编辑会话的实时模型与选择。仅在所属编辑器的 UI 线程访问。</summary>
public interface IEditorContext : INotifyPropertyChanged
{
    /// <summary>临时离开或结束编辑时为 false。异步回写前还应核对目标节点。</summary>
    bool IsActive { get; }

    /// <summary>属性可直接编辑。直接改动节点集合会绕过编辑器的层级校验与选择维护。</summary>
    SceneSettings Scene { get; }

    INode? SelectedNode { get; }

    bool Select(INode node);

    /// <summary>将节点移至目标父节点下的指定位置。索引以移动后的顺序为准。</summary>
    bool Move(INode node, INode parent, int index);

    void AddLayer();

    void DeleteSelection();
}
