using System.Collections.ObjectModel;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Shared.Abstractions.Models.FeatureHost;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Attributes.Schema;
using OhMyLockScreen.Shared.Helpers.Serialization;
using OhMyLockScreen.Shared.Models.FeatureHost;

namespace OhMyLockScreen.Shared.Models.Scene;

public partial class SceneSettings : ObservableObject, IFeatureContainer, INode, ISceneMetadata
{
    [JsonIgnore]
    public Guid NodeId
    {
        get => SceneId;
        set => SceneId = value;
    }

    [ObservableProperty]
    [property: JsonConverter(typeof(SceneIdJsonConverter))]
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
    [property: SchemaAnnotation("场景卡片缩略图的 64 位小写 SHA-256 Blob ID，为空时无预览图。", Pattern = "^[0-9a-f]{64}$")]
    private string? _previewImageBlobId;
    [ObservableProperty]
    private BackgroundSettings _background = new();
    [ObservableProperty]
    private ObservableCollection<FeatureInfo> _features = [];
    [ObservableProperty]
    private ObservableCollection<LayerSettings> _layers = [];

    public IEnumerable<INode> EnumerateChildren() => Layers;
}
