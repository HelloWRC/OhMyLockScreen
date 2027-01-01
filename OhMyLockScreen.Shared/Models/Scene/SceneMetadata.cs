using System.Text.Json.Serialization;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Helpers.Serialization;

namespace OhMyLockScreen.Shared.Models.Scene;

/// <summary>独立存储于 metadata.json 的轻量场景元数据，不依赖 UI 线程对象。</summary>
public sealed class SceneMetadata : ISceneMetadata
{
    [JsonConverter(typeof(SceneIdJsonConverter))]
    public Guid SceneId { get; set; }
    public string Name { get; set; } = "新场景";
    public string Description { get; set; } = "";
    public string Author { get; set; } = "";
    public string License { get; set; } = "";
    public string? PreviewImageBlobId { get; set; }

    public static SceneMetadata From(ISceneMetadata source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new SceneMetadata
        {
            SceneId = source.SceneId,
            Name = source.Name ?? string.Empty,
            Description = source.Description ?? string.Empty,
            Author = source.Author ?? string.Empty,
            License = source.License ?? string.Empty,
            PreviewImageBlobId = string.IsNullOrWhiteSpace(source.PreviewImageBlobId) ? null : source.PreviewImageBlobId
        };
    }

    public static SceneMetadata From(SceneInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        return new SceneMetadata
        {
            SceneId = info.Id,
            Name = info.Name ?? string.Empty,
            Description = info.Description ?? string.Empty,
            Author = info.Author ?? string.Empty,
            License = info.License ?? string.Empty,
            PreviewImageBlobId = string.IsNullOrWhiteSpace(info.PreviewImageBlobId) ? null : info.PreviewImageBlobId
        };
    }

    public SceneInfo ToSceneInfo() => new(
        SceneId,
        Name ?? string.Empty,
        Description ?? string.Empty,
        Author ?? string.Empty,
        License ?? string.Empty,
        string.IsNullOrWhiteSpace(PreviewImageBlobId) ? null : PreviewImageBlobId);

    public void ApplyTo(ISceneMetadata target)
    {
        ArgumentNullException.ThrowIfNull(target);
        target.SceneId = SceneId;
        target.Name = Name ?? string.Empty;
        target.Description = Description ?? string.Empty;
        target.Author = Author ?? string.Empty;
        target.License = License ?? string.Empty;
        target.PreviewImageBlobId = string.IsNullOrWhiteSpace(PreviewImageBlobId) ? null : PreviewImageBlobId;
    }
}
