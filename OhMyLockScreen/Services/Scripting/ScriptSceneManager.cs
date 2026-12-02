using OhMyLockScreen.Abstractions.Services.Mcp;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using OhMyLockScreen.Shared.Models.Scene;

namespace OhMyLockScreen.Services.Scripting;

public sealed class ScriptSceneManager
{
    private readonly ISceneService _scenes;
    private readonly ISceneBlobStorageService _blobs;
    private readonly ISceneEditorSessionService _session;

    internal ScriptSceneManager(
        ISceneService scenes,
        ISceneBlobStorageService blobs,
        ISceneEditorSessionService session)
    {
        _scenes = scenes;
        _blobs = blobs;
        _session = session;
    }

    public string ActiveSceneId => _scenes.ActiveSceneId.ToString("D");

    public IReadOnlyList<ScriptSceneSummary> GetScenes()
    {
        var activeId = _scenes.ActiveSceneId;
        var openId = _session.CurrentScene?.SceneId;
        return _scenes.GetScenes()
            .Select(scene => new ScriptSceneSummary(
                scene.Id.ToString("D"),
                scene.Name,
                scene.Description,
                scene.Author,
                scene.License,
                scene.PreviewImageBlobId,
                scene.Id == activeId,
                openId == scene.Id))
            .ToArray();
    }

    public SceneSettings Load(object sceneId)
    {
        var id = ParseSceneId(sceneId, nameof(sceneId));
        return _scenes.Load(id);
    }

    public SceneSettings Create(string name) => _scenes.Create(name);

    public SceneSettings Duplicate(object sceneId)
    {
        var id = ParseSceneId(sceneId, nameof(sceneId));
        return _scenes.Duplicate(id);
    }

    public void Delete(object sceneId)
    {
        var id = ParseSceneId(sceneId, nameof(sceneId));
        if (_session.CurrentScene?.SceneId == id)
        {
            throw new InvalidOperationException("无法删除当前正在编辑器中打开的场景，请先在编辑器打开其他场景。");
        }

        _scenes.Delete(id);
    }

    public void SetActive(object sceneId)
    {
        var id = ParseSceneId(sceneId, nameof(sceneId));
        _scenes.SetActive(id);
    }

    public bool Save(SceneSettings? scene = null)
    {
        var target = scene ?? _session.CurrentScene
            ?? throw new InvalidOperationException("当前未打开场景，请先打开编辑器或传入要保存的 SceneSettings。");

        _scenes.QueueSave(target);
        _scenes.FlushPending();

        if (_session.ActiveEditorViewModel is { } editor)
        {
            if (ReferenceEquals(editor.Scene, target))
            {
                editor.RefreshSaveStatus();
            }
            else if (editor.Scene?.SceneId == target.SceneId)
            {
                // 若脚本修改并保存了 load() 返回的独立副本，同步刷新编辑器中的视图模型以防覆盖。
                editor.Open(target.SceneId);
            }
        }

        return true;
    }

    public OpenSceneResult Open(object sceneId)
    {
        var id = ParseSceneId(sceneId, nameof(sceneId));
        return _session.OpenSceneOnUiThread(id, _scenes);
    }

    public void Reload() => _scenes.Reload();

    public bool HasBlob(object sceneId, string blobId)
    {
        var id = ParseSceneId(sceneId, nameof(sceneId));
        return _blobs.GetBlobUri(id, blobId) != null;
    }

    public string? GetBlobUri(object sceneId, string blobId)
    {
        var id = ParseSceneId(sceneId, nameof(sceneId));
        return _blobs.GetBlobUri(id, blobId)?.ToString();
    }

    internal static Guid ParseSceneId(object? value, string paramName) => value switch
    {
        Guid guid when guid != Guid.Empty => guid,
        string str when Guid.TryParse(str.Trim(), out var parsed) && parsed != Guid.Empty => parsed,
        _ => throw new ArgumentException($"无效的场景 ID '{value}'。", paramName)
    };
}

public sealed record ScriptSceneSummary(
    string Id,
    string Name,
    string Description,
    string Author,
    string License,
    string? PreviewImageBlobId,
    bool IsActive,
    bool IsOpen);
