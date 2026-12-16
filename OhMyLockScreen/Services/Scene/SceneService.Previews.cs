using Microsoft.Extensions.Logging;
using OhMyLockScreen.Shared.Models.Scene;

namespace OhMyLockScreen.Services.Scene;

public sealed partial class SceneService
{
    internal readonly record struct PreviewRequest(Guid SceneId, Guid Revision);

    private readonly Dictionary<Guid, Guid> _previewRequests = [];
    private readonly Dictionary<Guid, string> _previewFiles = [];
    private Dictionary<Guid, string>? _scannedPreviewFiles;
    private HashSet<Guid>? _scannedPendingPreviews;
    private readonly string _previewsPath;

    private string PendingPreviewPath(Guid id) => Path.Combine(_previewsPath, $"{id:N}.pending");

    private void RestorePreviews()
    {
        var (files, pending) = ScanPreviewDirectory();
        foreach (var id in pending)
        {
            if (_scenes.TryGetValue(id, out var info) && info.PreviewImageBlobId == null)
            {
                _previewRequests.TryAdd(id, Guid.NewGuid());
            }
        }

        foreach (var (id, name) in files)
        {
            if (_scenes.TryGetValue(id, out var info) && info.PreviewImageBlobId == null)
            {
                _previewFiles[id] = name;
            }
        }
    }

    private (Dictionary<Guid, string> Files, HashSet<Guid> Pending) ScanPreviewDirectory()
    {
        var files = new Dictionary<Guid, string>();
        var pending = new HashSet<Guid>();
        try
        {
            if (!Directory.Exists(_previewsPath))
            {
                return (files, pending);
            }

            foreach (var path in Directory.EnumerateFiles(_previewsPath))
            {
                var name = Path.GetFileName(path);
                var parts = name.Split('.');
                if (!Guid.TryParseExact(parts[0], "N", out var id) || id == Guid.Empty)
                {
                    continue;
                }

                if (parts is [_, "pending"])
                {
                    pending.Add(id);
                }
                else if (parts is [_, var revision, "png"] && Guid.TryParseExact(revision, "N", out _))
                {
                    files[id] = name;
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(error, "无法恢复本机场景预览图");
        }

        return (files, pending);
    }

    private void SetScannedPreviews(Dictionary<Guid, string> files, HashSet<Guid> pending)
    {
        _scannedPreviewFiles = files;
        _scannedPendingPreviews = pending;
        foreach (var (id, info) in _scenes)
        {
            ApplyScannedPreviewForScene(id, info);
        }
    }

    private void ApplyScannedPreviewForScene(Guid id, SceneInfo info)
    {
        if (info.PreviewImageBlobId != null)
        {
            _scannedPendingPreviews?.Remove(id);
            _scannedPreviewFiles?.Remove(id);
            return;
        }

        if (_scannedPendingPreviews?.Remove(id) == true)
        {
            _previewRequests.TryAdd(id, Guid.NewGuid());
        }

        if (_scannedPreviewFiles?.Remove(id, out var name) == true)
        {
            _previewFiles.TryAdd(id, name);
        }
    }

    // 只持久化是否需要截图。每次成功保存都更换内存中的版本，使正在生成的旧图失效。
    private void SchedulePreview(Guid id)
    {
        if (_scenes[id].PreviewImageBlobId != null)
        {
            RemovePreview(id);
            return;
        }

        _previewRequests[id] = Guid.NewGuid();
        try
        {
            var marker = PendingPreviewPath(id);
            if (!File.Exists(marker))
            {
                Directory.CreateDirectory(_previewsPath);
                using var file = File.Create(marker);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(error, "无法保存场景预览图任务：{SceneId}", id);
        }
    }

    private void RemovePreview(Guid id)
    {
        _previewRequests.Remove(id);
        DeletePreviewFile(PendingPreviewPath(id));
        if (_previewFiles.Remove(id, out var name))
        {
            DeletePreviewFile(Path.Combine(_previewsPath, name));
        }
    }

    private void DeletePreviewFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(error, "无法清理本机场景预览图文件");
        }
    }

    internal Uri? GetAutoPreviewUri(Guid id)
    {
        lock (_sync)
        {
            return _previewFiles.TryGetValue(id, out var name)
                ? new Uri($"ms-appdata:///local/ScenePreviews/{name}")
                : null;
        }
    }

    internal PreviewRequest[] GetPendingPreviews()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return [];
            }

            return _previewRequests
                .Where(pair => !_pending.ContainsKey(pair.Key))
                .Select(pair => new PreviewRequest(pair.Key, pair.Value))
                .ToArray();
        }
    }

    internal bool IsPreviewCurrent(PreviewRequest request)
    {
        lock (_sync)
        {
            return !_disposed && !_pending.ContainsKey(request.SceneId)
                && _previewRequests.TryGetValue(request.SceneId, out var revision) && revision == request.Revision
                && _scenes.TryGetValue(request.SceneId, out var info) && info.PreviewImageBlobId == null;
        }
    }

    internal async Task<bool> PublishPreviewAsync(PreviewRequest request, byte[] png, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!IsPreviewCurrent(request))
        {
            return false;
        }

        Directory.CreateDirectory(_previewsPath);
        var temporary = Path.Combine(_previewsPath, $"{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllBytesAsync(temporary, png, token).ConfigureAwait(false);
            lock (_sync)
            {
                token.ThrowIfCancellationRequested();
                var id = request.SceneId;
                if (!IsPreviewCurrent(request) || !File.Exists(GetPath(id)))
                {
                    return false;
                }

                var name = $"{id:N}.{request.Revision:N}.png";
                File.Move(temporary, Path.Combine(_previewsPath, name));
                RemovePreview(id);
                _previewFiles[id] = name;
                return true;
            }
        }
        finally
        {
            DeletePreviewFile(temporary);
        }
    }
}
