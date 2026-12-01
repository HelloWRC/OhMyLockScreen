using System.Collections.ObjectModel;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Shared.Abstractions.Models.FeatureHost;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Models.FeatureHost;

namespace OhMyLockScreen.Shared.Models.Scene;

public partial class SceneSettings : ObservableObject, IFeatureContainer, INode
{
    [JsonIgnore]
    public Guid NodeId
    {
        get => SceneId;
        set => SceneId = value;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NodeId))]
    private Guid _sceneId = Guid.NewGuid();
    [ObservableProperty]
    private string _name = "新场景";
    [ObservableProperty]
    private string _description = "";
    [ObservableProperty]
    private string _author = "";
    [ObservableProperty]
    private string _license = "";
    [ObservableProperty]
    private string? _previewImageBlobId;
    [ObservableProperty]
    private BackgroundSettings _background = new();
    [ObservableProperty]
    private ObservableCollection<FeatureInfo> _features = [];
    [ObservableProperty]
    private ObservableCollection<LayerSettings> _layers = [];

    public IEnumerable<INode> EnumerateChildren() => Layers;
}
