using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Shared.Abstractions.Models;
using OhMyLockScreen.Shared.Abstractions.Models.FeatureHost;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Attributes.Schema;
using OhMyLockScreen.Shared.Models.FeatureHost;

namespace OhMyLockScreen.Shared.Models.Scene;

public partial class ComponentSettings : SettingsWithClientSettingsBase<IComponentSettings>, IFeatureContainer, INode
{
    [ObservableProperty]
    private Guid _nodeId = Guid.NewGuid();

    [ObservableProperty]
    private string _name = "";
    /// <summary>
        /// 组件 Id
        /// </summary>
        [ObservableProperty]
    private string _id = "";
    [ObservableProperty]
    private ObservableCollection<FeatureInfo> _features = [];
    [ObservableProperty]
    [property: SchemaAnnotation("显隐优先级高于按规则隐藏与组件运行时隐藏；设为 false 时在编辑器与锁屏均完全折叠，且向子树继承。")]
    private bool _isVisible = true;
    [ObservableProperty]
    [property: SchemaAnnotation("为 true 时仅禁用编辑器画布内的点选、拖拽与拖放落点，不影响锁屏运行态，向子树继承。")]
    private bool _isLocked;

    public IEnumerable<INode> EnumerateChildren() =>
        Settings is IComponentContainerSettings container ? container.Children : [];
}
