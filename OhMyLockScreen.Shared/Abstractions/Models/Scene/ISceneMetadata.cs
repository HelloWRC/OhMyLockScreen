namespace OhMyLockScreen.Shared.Abstractions.Models.Scene;

/// <summary>场景元数据契约，由 <see cref="Models.Scene.SceneMetadata"/> 与 <see cref="Models.Scene.SceneSettings"/> 共同实现。</summary>
public interface ISceneMetadata
{
    Guid SceneId { get; set; }
    string Name { get; set; }
    string Description { get; set; }
    string Author { get; set; }
    string License { get; set; }
    string? PreviewImageBlobId { get; set; }
}
