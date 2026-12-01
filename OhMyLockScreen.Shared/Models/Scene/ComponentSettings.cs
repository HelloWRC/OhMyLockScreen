using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Shared.Abstractions.Models;
using OhMyLockScreen.Shared.Abstractions.Models.FeatureHost;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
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
    private bool _isVisible = true;
    [ObservableProperty]
    private bool _isLocked;

    public IEnumerable<INode> EnumerateChildren() =>
        Settings is IComponentContainerSettings container ? container.Children : [];
}
