using System.Text.Json;
using Microsoft.Extensions.Logging;
using OhMyLockScreen.Core.Helpers;
using OhMyLockScreen.Shared.Abstractions.Models.FeatureHost;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using OhMyLockScreen.Shared.Extensions.Scene;
using OhMyLockScreen.Shared.Models.Scene;

namespace OhMyLockScreen.Services.Scene;
/// <summary>只保留摘要与不可变的序列化快照，不跨视图共享可变模型或 UI 对象。</summary>
public sealed partial class SceneService : ISceneService, IDisposable
{
    internal const string MetadataFileName = "metadata.json";
    private const string SceneImportTemporaryPrefix = ".scene-import-";
    private static readonly JsonSerializerOptions MetadataSerializerOptions = new()
    {
        WriteIndented = true
    };
    private static readonly TimeSpan[] DefaultSnapshotRetryDelays =
    [
        TimeSpan.FromMilliseconds(20),
        TimeSpan.FromMilliseconds(50),
        TimeSpan.FromMilliseconds(100),
        TimeSpan.FromMilliseconds(200),
        TimeSpan.FromMilliseconds(400)
    ];
    private readonly object _sync = new();
    private readonly SettingsService _settings;
    private readonly ILogger<SceneService> _logger;
    private readonly Action<string, string> _replaceFile;
    private readonly Action<string> _deleteTemporaryFile;
    private readonly Action<TimeSpan> _retryDelay;
    private readonly IReadOnlyList<TimeSpan> _retryDelays;
    private readonly Dictionary<Guid, SceneInfo> _scenes = [];
    private readonly Dictionary<Guid, byte[]> _pending = [];
    private readonly Dictionary<Guid, byte[]> _savedSnapshots = [];
    private readonly Dictionary<Guid, Exception> _saveErrors = [];
    private readonly List<string> _loadErrors = [];
    private readonly HashSet<string> _loadErrorFolders = new(StringComparer.OrdinalIgnoreCase);
    private readonly Timer _saveTimer;
    private bool _initialized;
    private bool _sceneListLoaded;
    private bool _disposed;
    private bool _saveScheduled;
    internal bool WasSceneListScannedDuringInitialize { get; private set; }
    public SceneService(SettingsService settings, ILogger<SceneService> logger, string dataPath)
        : this(settings, logger, dataPath, replaceFile: null, deleteTemporaryFile: null, retryDelay: null, retryDelays: null)
    {
    }

    internal SceneService(
        SettingsService settings,
        ILogger<SceneService> logger,
        string dataPath,
        Action<string, string>? replaceFile = null,
        Action<string>? deleteTemporaryFile = null,
        Action<TimeSpan>? retryDelay = null,
        IReadOnlyList<TimeSpan>? retryDelays = null)
    {
        _settings = settings;
        _logger = logger;
        ScenesPath = Path.Combine(dataPath, "Scenes");
        _previewsPath = Path.Combine(dataPath, "ScenePreviews");
        _replaceFile = replaceFile ?? ConfigureFileHelper.ReplaceSnapshot;
        _deleteTemporaryFile = deleteTemporaryFile ?? File.Delete;
        _retryDelay = retryDelay ?? Thread.Sleep;
        _retryDelays = retryDelays ?? DefaultSnapshotRetryDelays;
        _saveTimer = new Timer(_ => FlushPending(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public string ScenesPath
    {
        get;
    }

    public Guid ActiveSceneId
    {
        get
        {
            lock (_sync)
            {
                return _settings.Settings.ActiveSceneId ?? Guid.Empty;
            }
        }
    }

    public IReadOnlyList<string> LoadErrors
    {
        get
        {
            lock (_sync)
            {
                if (_initialized && !_disposed)
                {
                    EnsureSceneListLoaded();
                }

                return _loadErrors.ToArray();
            }
        }
    }

    public event EventHandler<SceneChangedEventArgs>? SceneSaved;
    public event EventHandler<SceneChangedEventArgs>? ActiveSceneChanged;
    public event EventHandler<SceneChangedEventArgs>? SaveFailed;
    public void Initialize()
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_initialized)
            {
                return;
            }

            Directory.CreateDirectory(ScenesPath);
            _initialized = true;
            if (!_settings.ReadOnly) EnsureActiveSceneAvailable();
            WasSceneListScannedDuringInitialize = _sceneListLoaded;
        }
    }

    public IReadOnlyList<SceneInfo> GetScenes()
    {
        lock (_sync)
        {
            EnsureReady();
            EnsureSceneListLoaded();
            return GetOrderedScenesLocked();
        }
    }

    public SceneInfo? TryGetCachedSceneInfo(Guid id)
    {
        if (id == Guid.Empty)
        {
            return null;
        }

        lock (_sync)
        {
            return _scenes.GetValueOrDefault(id);
        }
    }

    public async Task<IReadOnlyList<Guid>> EnumerateSceneIdsAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_sync)
        {
            EnsureReady();
            if (_sceneListLoaded)
            {
                return GetOrderedScenesLocked().Select(scene => scene.Id).ToArray();
            }
        }

        var scan = await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            Directory.CreateDirectory(ScenesPath);
            var ids = new List<Guid>();
            var invalidFolders = new List<(string FolderName, string Message)>();
            foreach (var directory in Directory.EnumerateDirectories(ScenesPath).Order(StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var folderName = Path.GetFileName(directory);
                if (folderName.StartsWith(SceneImportTemporaryPrefix, StringComparison.Ordinal))
                {
                    continue;
                }

                var path = Path.Combine(directory, "scene.json");
                if (!File.Exists(path))
                {
                    continue;
                }

                try
                {
                    ids.Add(ReadDirectoryId(directory));
                }
                catch (Exception exception)
                {
                    invalidFolders.Add((folderName, exception.Message));
                    _logger.LogError(exception, "无法加载场景：{Path}", path);
                }
            }

            var previews = ScanPreviewDirectory();
            return (Ids: ids, InvalidFolders: invalidFolders, Previews: previews);
        }, cancellationToken).ConfigureAwait(false);

        lock (_sync)
        {
            EnsureReady();
            SetScannedPreviews(scan.Previews.Files, scan.Previews.Pending);
            foreach (var (folderName, message) in scan.InvalidFolders)
            {
                RecordLoadErrorLocked(folderName, message);
            }

            var ordered = new List<Guid>(scan.Ids.Count + _scenes.Count);
            var seen = new HashSet<Guid>();
            foreach (var id in scan.Ids)
            {
                if (seen.Add(id))
                {
                    ordered.Add(id);
                }
            }

            foreach (var id in _scenes.Keys)
            {
                if (seen.Add(id))
                {
                    ordered.Add(id);
                }
            }

            return ordered;
        }
    }

    public async Task<SceneInfo?> LoadSceneInfoAsync(Guid id, CancellationToken cancellationToken = default)
    {
        if (id == Guid.Empty)
        {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        string directory;
        string scenePath;
        string metadataPath;
        lock (_sync)
        {
            EnsureReady();
            if (_scenes.TryGetValue(id, out var cached))
            {
                ApplyScannedPreviewForScene(id, cached);
                return cached;
            }

            directory = GetDirectory(id);
            scenePath = Path.Combine(directory, "scene.json");
            metadataPath = Path.Combine(directory, MetadataFileName);
        }

        SceneMetadata? metadata = null;
        string? errorMessage = null;
        try
        {
            metadata = await LoadSceneMetadataFromDiskAsync(id, directory, scenePath, metadataPath, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            errorMessage = exception.Message;
            _logger.LogError(exception, "无法加载场景：{Path}", scenePath);
        }

        lock (_sync)
        {
            EnsureReady();
            if (_scenes.TryGetValue(id, out var existing))
            {
                ApplyScannedPreviewForScene(id, existing);
                return existing;
            }

            if (metadata == null)
            {
                if (errorMessage != null)
                {
                    RecordLoadErrorLocked(Path.GetFileName(directory), errorMessage);
                }

                return null;
            }

            var info = metadata.ToSceneInfo();
            _scenes.Add(id, info);
            ApplyScannedPreviewForScene(id, info);
            return info;
        }
    }

    public IReadOnlyList<SceneInfo> CompleteAsyncSceneListLoad()
    {
        lock (_sync)
        {
            EnsureReady();
            if (!_sceneListLoaded)
            {
                FinalizeSceneListLocked();
            }

            return GetOrderedScenesLocked();
        }
    }

    public void Reload()
    {
        FlushPending();
        lock (_sync)
        {
            EnsureReady();
            if (_pending.Count != 0)
            {
                throw new IOException("存在尚未保存的场景，请先解决保存失败问题。");
            }

            // The editor and lock screen can run in separate processes. Re-read
            // the active selection before resetting cached scene state.
            _settings.ReloadSettings();
            _scenes.Clear();
            _previewRequests.Clear();
            _previewFiles.Clear();
            _scannedPreviewFiles = null;
            _scannedPendingPreviews = null;
            _savedSnapshots.Clear();
            _saveErrors.Clear();
            _loadErrors.Clear();
            _loadErrorFolders.Clear();
            _sceneListLoaded = false;
            Directory.CreateDirectory(ScenesPath);
            if (!_settings.ReadOnly) EnsureActiveSceneAvailable();
        }

        ActiveSceneChanged?.Invoke(this, new SceneChangedEventArgs(ActiveSceneId));
    }

    public bool HasPendingChanges(Guid id)
    {
        lock (_sync)
        {
            return _pending.ContainsKey(id);
        }
    }

    public Exception? GetSaveError(Guid id)
    {
        lock (_sync)
        {
            return _saveErrors.GetValueOrDefault(id);
        }
    }

    public SceneSettings Load(Guid id)
    {
        lock (_sync)
        {
            RequireScene(id);
            if (_pending.TryGetValue(id, out var snapshot))
            {
                using var stream = new MemoryStream(snapshot, writable: false);
                return ConfigureFileHelper.LoadConfigUnWrapped<SceneSettings>(stream);
            }

            var path = GetPath(id);
            // The helper creates defaults for absent files; an existing scene must never be replaced that way.
            if (!File.Exists(path))
            {
                throw new FileNotFoundException("场景文件已被移除。", path);
            }

            var scene = ReadScene(path, id);

            var metadataPath = GetMetadataPath(id);
            if (TryReadMetadataFile(metadataPath, id, out var metadata) && metadata != null)
            {
                metadata.ApplyTo(scene);
            }

            if (!_savedSnapshots.ContainsKey(id))
            {
                _savedSnapshots[id] = Serialize(scene);
            }

            return scene;
        }
    }

    private SceneSettings ReadScene(string path, Guid id)
    {
        if (!_settings.ReadOnly)
        {
            return ConfigureFileHelper.LoadExistingConfig<SceneSettings>(path, ConfigureFileHelper.IsBackupEnabled, Validate);
        }

        // 桌面读取不能重建默认文件、迁移旧格式或回写备份。
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        var scene = ConfigureFileHelper.LoadConfigUnWrapped<SceneSettings>(stream);
        Validate(scene);
        return scene;

        void Validate(SceneSettings value)
        {
            if (value.SceneId != id)
            {
                throw new InvalidDataException("场景标识与文件名不一致。");
            }

            ValidateSceneStructure(value);
        }
    }

    private static void ValidateSceneStructure(SceneSettings scene)
    {
        // JSON 中的显式 null 会覆盖模型的默认集合，错误可能直到挂载 XAML 时才暴露。
        if (scene.Background == null)
        {
            throw new InvalidDataException("场景背景设置为空。");
        }

        ValidateNode(scene);

        static void ValidateNode(INode? node)
        {
            if (node is null or ComponentSettings { Id: null })
            {
                throw new InvalidDataException("场景节点或组件标识为空。");
            }

            if (node is IFeatureContainer container
                && (container.Features == null || container.Features.Any(item => item?.Id == null)))
            {
                throw new InvalidDataException("场景特性集合、特性或特性标识为空。");
            }

            var layout = node is ComponentSettings component
                ? component.Settings as ILayoutSettings
                : node as ILayoutSettings;
            if (layout != null && (layout.Rows == null || layout.Columns == null
                || layout.Rows.Any(row => row == null) || layout.Columns.Any(column => column == null)))
            {
                throw new InvalidDataException("网格行列集合或定义为空。");
            }

            var children = node.EnumerateChildren() ?? throw new InvalidDataException("子节点集合为空。");
            foreach (var child in children)
            {
                ValidateNode(child);
            }
        }
    }

    internal void RequireWritable()
    {
        if (_settings.ReadOnly) throw new InvalidOperationException("桌面预览不能修改场景。");
    }

    public SceneSettings Create(string name)
    {
        RequireWritable();
        lock (_sync)
        {
            EnsureReady();
        }

        var scene = DefaultSceneFactory.Create(ValidateName(name));
        Add(scene);
        return scene;
    }

    public SceneSettings Duplicate(Guid id)
    {
        RequireWritable();
        var scene = Load(id);
        var sourceDirectory = GetSceneDirectory(id);
        scene.RegenerateNodeIds();
        scene.Name += " 副本";
        // Relative resource paths keep the copied scene independent of the original.
        CopyResources(sourceDirectory, GetDirectory(scene.SceneId));
        Add(scene);
        return scene;
    }

    private void Add(SceneSettings scene)
    {
        lock (_sync)
        {
            EnsureReady();
            var metadata = SceneMetadata.From(scene);
            WriteSnapshot(scene.SceneId, Serialize(scene), metadata);
            _scenes.Add(scene.SceneId, CreateInfo(scene));
            SchedulePreview(scene.SceneId);
        }

        SceneSaved?.Invoke(this, new SceneChangedEventArgs(scene.SceneId));
    }

    public void Delete(Guid id)
    {
        RequireWritable();
        lock (_sync)
        {
            RequireScene(id);
            var activeId = ActiveSceneId;
            if (id == activeId)
            {
                throw new InvalidOperationException("请先启用另一个锁屏场景，再删除此场景。");
            }

            var directory = GetSceneDirectory(id);
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException("无法删除作为链接的场景目录。");
            }

            // GetSceneDirectory accepts only known GUIDs and verifies the resolved root.
            using var exclusive = SceneUsage.Acquire(ScenesPath, id, deleting: true);
            Directory.Delete(directory, recursive: true);
            _pending.Remove(id);
            _savedSnapshots.Remove(id);
            _saveErrors.Remove(id);
            _scenes.Remove(id);
            RemovePreview(id);
            if (_settings.Settings.LastEditedSceneId == id)
            {
                _settings.Settings.LastEditedSceneId = activeId;
            }
        }

        SceneSaved?.Invoke(this, new SceneChangedEventArgs(id));
    }

    public void SetActive(Guid id)
    {
        RequireWritable();
        lock (_sync)
        {
            RequireScene(id);
            // Validate the selected file before changing the persisted choice.
            _ = Load(id);
            if (ActiveSceneId == id)
            {
                return;
            }

            _settings.Settings.ActiveSceneId = id;
        }

        ActiveSceneChanged?.Invoke(this, new SceneChangedEventArgs(id) { IsActivationOnly = true });
    }

    public void QueueSave(SceneSettings scene)
    {
        RequireWritable();
        ArgumentNullException.ThrowIfNull(scene);
        _ = ValidateName(scene.Name);
        // Serialize on the caller's view thread, before the background timer can run.
        var snapshot = Serialize(scene);
        lock (_sync)
        {
            RequireScene(scene.SceneId);
            if (_pending.TryGetValue(scene.SceneId, out var queued) && queued.AsSpan().SequenceEqual(snapshot))
            {
                return;
            }

            if (!_pending.ContainsKey(scene.SceneId) && _savedSnapshots.TryGetValue(scene.SceneId, out var saved) && saved.AsSpan().SequenceEqual(snapshot))
            {
                return;
            }

            _pending[scene.SceneId] = snapshot;
            _saveErrors.Remove(scene.SceneId);
            _scenes[scene.SceneId] = CreateInfo(scene);
            if (!_saveScheduled)
            {
                _saveScheduled = true;
                _saveTimer.Change(400, Timeout.Infinite);
            }
        }
    }

    public void FlushPending()
    {
        List<SceneChangedEventArgs> results = [];
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _saveTimer.Change(Timeout.Infinite, Timeout.Infinite);
            _saveScheduled = false;
            foreach (var (id, snapshot) in _pending.ToArray())
            {
                try
                {
                    var metadata = _scenes.TryGetValue(id, out var info)
                        ? SceneMetadata.From(info)
                        : ReadMetadataFromSceneBytes(snapshot, id);
                    WriteSnapshot(id, snapshot, metadata);
                    _pending.Remove(id);
                    _saveErrors.Remove(id);
                    SchedulePreview(id);
                    results.Add(new SceneChangedEventArgs(id));
                }
                catch (Exception exception)
                {
                    _saveErrors[id] = exception;
                    _logger.LogError(exception, "自动保存场景失败：{SceneId}", id);
                    results.Add(new SceneChangedEventArgs(id, exception));
                }
            }
        }

        foreach (var result in results)
        {
            if (result.Error == null)
            {
                SceneSaved?.Invoke(this, result);
            }
            else
            {
                SaveFailed?.Invoke(this, result);
            }
        }
    }

    private void WriteSnapshot(Guid id, byte[] snapshot, SceneMetadata metadata)
    {
        var path = GetPath(id);
        Directory.CreateDirectory(GetDirectory(id));
        var temporaryPath = path + ".tmp";
        try
        {
            ExecuteWithTransientFileRetry(
                () =>
                {
                    using var stream = new FileStream(temporaryPath, FileMode.Create, FileAccess.Write, FileShare.None);
                    stream.Write(snapshot);
                    stream.Flush(flushToDisk: true);
                },
                canRetry: () => !Directory.Exists(temporaryPath));

            // 杀毒软件和索引服务可能短暂独占目标文件。
            ExecuteWithTransientFileRetry(
                () => _replaceFile(temporaryPath, path),
                canRetry: () => !Directory.Exists(path));
            _savedSnapshots[id] = snapshot;
        }
        finally
        {
            TryDeleteTemporaryFile(temporaryPath);
        }

        WriteMetadataFile(GetMetadataPath(id), SerializeMetadata(metadata));
    }

    private void WriteMetadataFile(string metadataPath, byte[] payload)
    {
        var temporaryPath = metadataPath + ".tmp";
        try
        {
            ExecuteWithTransientFileRetry(
                () =>
                {
                    using var stream = new FileStream(temporaryPath, FileMode.Create, FileAccess.Write, FileShare.None);
                    stream.Write(payload);
                    stream.Flush(flushToDisk: true);
                },
                canRetry: () => !Directory.Exists(temporaryPath));

            ExecuteWithTransientFileRetry(
                () => ConfigureFileHelper.ReplaceSnapshot(temporaryPath, metadataPath),
                canRetry: () => !Directory.Exists(metadataPath));
        }
        finally
        {
            TryDeleteTemporaryFile(temporaryPath);
        }
    }

    private void TryWriteMetadataSilently(string metadataPath, SceneMetadata metadata)
    {
        if (_settings.ReadOnly) return;
        try
        {
            WriteMetadataFile(metadataPath, SerializeMetadata(metadata));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(exception, "静默写入场景元数据文件失败：{Path}", metadataPath);
        }
    }

    private void ExecuteWithTransientFileRetry(Action action, Func<bool> canRetry)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (Exception exception) when (
                attempt < _retryDelays.Count
                && IsTransientFileLockException(exception)
                && canRetry())
            {
                _retryDelay(_retryDelays[attempt]);
            }
        }
    }

    private static bool IsTransientFileLockException(Exception exception) =>
        exception is UnauthorizedAccessException
        || (exception is IOException and not FileNotFoundException and not DirectoryNotFoundException and not PathTooLongException);

    private void TryDeleteTemporaryFile(string temporaryPath)
    {
        if (!File.Exists(temporaryPath))
        {
            return;
        }

        try
        {
            _deleteTemporaryFile(temporaryPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(exception, "清理临时场景快照文件失败：{Path}", temporaryPath);
        }
    }

    public string GetSceneDirectory(Guid id)
    {
        lock (_sync)
        {
            RequireScene(id);
            return GetDirectory(id);
        }
    }

    internal T WithSceneDirectory<T>(Guid id, Func<string, T> action)
    {
        lock (_sync)
        {
            RequireScene(id);
            return action(GetDirectory(id));
        }
    }

    private Guid ReadDirectoryId(string directory)
    {
        if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
        {
            throw new IOException("场景目录不能是链接。");
        }

        var name = Path.GetFileName(directory);
        var hyphenated = name.Length == 36;
        if (name.Length is not (32 or 36) || !Guid.TryParseExact(name, hyphenated ? "D" : "N", out var id)
            || id == Guid.Empty)
        {
            throw new InvalidDataException("场景目录名必须是有效的 GUID。");
        }

        if (hyphenated && Directory.Exists(Path.Combine(ScenesPath, id.ToString("N"))))
        {
            throw new InvalidDataException("已存在同一标识的不带连字符的场景目录。");
        }

        return id;
    }

    private string GetDirectory(Guid id)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("场景标识不能为空。", nameof(id));
        }

        var root = Path.GetFullPath(ScenesPath) + Path.DirectorySeparatorChar;
        var path = Path.GetFullPath(Path.Combine(ScenesPath, id.ToString("N")));
        if (!Directory.Exists(path))
        {
            // 手动复制的场景可能直接用 JSON 中带连字符的 ID 命名，原地使用它的正文和资产。
            var alternate = Path.GetFullPath(Path.Combine(ScenesPath, id.ToString("D")));
            if (File.Exists(Path.Combine(alternate, "scene.json")))
            {
                path = alternate;
            }
        }

        if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("场景目录超出数据目录。");
        }

        if (Directory.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
        {
            throw new IOException("场景目录不能是链接。");
        }

        return path;
    }

    private string GetPath(Guid id) => Path.Combine(GetDirectory(id), "scene.json");
    private string GetMetadataPath(Guid id) => Path.Combine(GetDirectory(id), MetadataFileName);

    private static void CopyResources(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var entry in Directory.EnumerateFileSystemEntries(source))
        {
            var name = Path.GetFileName(entry);
            if (name is "scene.json" or "scene.json.bak" or "scene.json.tmp"
                or MetadataFileName or "metadata.json.bak" or "metadata.json.tmp"
                || name.StartsWith(SceneBlobStorageService.TemporaryFilePrefix, StringComparison.Ordinal))
            {
                continue;
            }

            if ((File.GetAttributes(entry) & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException("无法复制场景中的链接资源。");
            }

            var target = Path.Combine(destination, name);
            if (Directory.Exists(entry))
            {
                CopyResources(entry, target);
            }
            else
            {
                File.Copy(entry, target, overwrite: false);
            }
        }
    }

    private static byte[] Serialize(SceneSettings scene)
    {
        using var stream = new MemoryStream();
        ConfigureFileHelper.SaveConfig(stream, scene, writeIndented: true);
        return stream.ToArray();
    }

    private static byte[] SerializeMetadata(SceneMetadata metadata) =>
        JsonSerializer.SerializeToUtf8Bytes(metadata, MetadataSerializerOptions);

    private static SceneInfo CreateInfo(ISceneMetadata metadata) => new(
        metadata.SceneId,
        metadata.Name ?? string.Empty,
        metadata.Description ?? string.Empty,
        metadata.Author ?? string.Empty,
        metadata.License ?? string.Empty,
        string.IsNullOrWhiteSpace(metadata.PreviewImageBlobId) ? null : metadata.PreviewImageBlobId);

    private static bool TryReadMetadataFile(string metadataPath, Guid expectedId, out SceneMetadata? metadata)
    {
        metadata = null;
        if (!File.Exists(metadataPath))
        {
            return false;
        }

        try
        {
            var bytes = File.ReadAllBytes(metadataPath);
            var parsed = JsonSerializer.Deserialize<SceneMetadata>(bytes, MetadataSerializerOptions);
            if (parsed == null || parsed.SceneId != expectedId || expectedId == Guid.Empty)
            {
                return false;
            }

            metadata = SceneMetadata.From(parsed);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
    }

    private async Task<SceneMetadata?> LoadSceneMetadataFromDiskAsync(
        Guid id,
        string directory,
        string scenePath,
        string metadataPath,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(scenePath))
        {
            return null;
        }

        if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
        {
            throw new IOException("场景目录不能是链接。");
        }

        if (File.Exists(metadataPath))
        {
            try
            {
                var metadataBytes = await File.ReadAllBytesAsync(metadataPath, cancellationToken).ConfigureAwait(false);
                var parsed = JsonSerializer.Deserialize<SceneMetadata>(metadataBytes, MetadataSerializerOptions);
                if (parsed != null && parsed.SceneId == id && id != Guid.Empty)
                {
                    return SceneMetadata.From(parsed);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
            {
                _logger.LogWarning(exception, "读取场景元数据文件失败，回退至 scene.json：{Path}", metadataPath);
            }
        }

        SceneMetadata migrated;
        try
        {
            var sceneBytes = await File.ReadAllBytesAsync(scenePath, cancellationToken).ConfigureAwait(false);
            migrated = ReadMetadataFromSceneBytes(sceneBytes, id);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is JsonException or InvalidDataException
            && ConfigureFileHelper.IsBackupEnabled && File.Exists(scenePath + ".bak"))
        {
            var backupPath = scenePath + ".bak";
            var backupBytes = await File.ReadAllBytesAsync(backupPath, cancellationToken).ConfigureAwait(false);
            // 卡片只读取摘要。完整场景在 UI 线程通过反序列化和标识校验后才能恢复。
            return ReadMetadataFromSceneBytes(backupBytes, id);
        }

        TryWriteMetadataSilently(metadataPath, migrated);
        return migrated;
    }

    private static SceneMetadata ReadMetadataFromSceneBytes(byte[] sceneBytes, Guid expectedId)
    {
        using var document = JsonDocument.Parse(sceneBytes);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("场景文件格式无效。");
        }

        if (!root.TryGetProperty(nameof(SceneSettings.SceneId), out var idElement)
            || idElement.ValueKind != JsonValueKind.String
            || !Guid.TryParse(idElement.GetString(), out var parsedId)
            || parsedId != expectedId
            || parsedId == Guid.Empty)
        {
            throw new InvalidDataException("场景标识与文件名不一致。");
        }

        return new SceneMetadata
        {
            SceneId = parsedId,
            Name = ReadJsonString(root, nameof(SceneSettings.Name), "新场景"),
            Description = ReadJsonString(root, nameof(SceneSettings.Description), string.Empty),
            Author = ReadJsonString(root, nameof(SceneSettings.Author), string.Empty),
            License = ReadJsonString(root, nameof(SceneSettings.License), string.Empty),
            PreviewImageBlobId = ReadNullableJsonString(root, nameof(SceneSettings.PreviewImageBlobId))
        };
    }

    private static string ReadJsonString(JsonElement root, string propertyName, string fallback) =>
        root.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? fallback
            : fallback;

    private static string? ReadNullableJsonString(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out var value) || value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var text = value.GetString();
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    private static string ValidateName(string name) => string.IsNullOrWhiteSpace(name) ? throw new ArgumentException("场景名称不能为空。", nameof(name)) : name.Trim();
    private void EnsureReady()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_initialized)
        {
            throw new InvalidOperationException("场景服务尚未初始化。");
        }
    }

    private void EnsureActiveSceneAvailable()
    {
        // Only fall back to scanning all scenes when no configured active scene file exists yet.
        if (_settings.Settings.ActiveSceneId is not { } activeId || activeId == Guid.Empty || !HasSceneFile(activeId))
        {
            EnsureSceneListLoaded();
            return;
        }

        if (_settings.Settings.LastEditedSceneId is not { } editedId
            || editedId == Guid.Empty
            || (editedId != activeId && !HasSceneEntry(editedId)))
        {
            _settings.Settings.LastEditedSceneId = activeId;
        }
    }

    private void EnsureSceneListLoaded()
    {
        if (_sceneListLoaded)
        {
            return;
        }

        Directory.CreateDirectory(ScenesPath);
        foreach (var directory in Directory.EnumerateDirectories(ScenesPath).Order(StringComparer.Ordinal))
        {
            var folderName = Path.GetFileName(directory);
            if (folderName.StartsWith(SceneImportTemporaryPrefix, StringComparison.Ordinal))
            {
                continue;
            }

            var path = Path.Combine(directory, "scene.json");
            if (!File.Exists(path))
            {
                continue;
            }

            try
            {
                var id = ReadDirectoryId(directory);
                if (_scenes.ContainsKey(id))
                {
                    // 保留枚举前已缓存的场景及待保存编辑。
                    continue;
                }

                var metadataPath = Path.Combine(directory, MetadataFileName);
                if (TryReadMetadataFile(metadataPath, id, out var metadata) && metadata != null)
                {
                    _scenes.Add(id, metadata.ToSceneInfo());
                }
                else
                {
                    var scene = ReadScene(path, id);

                    var migrated = SceneMetadata.From(scene);
                    _scenes.Add(id, migrated.ToSceneInfo());
                    _savedSnapshots[id] = Serialize(scene);
                    TryWriteMetadataSilently(metadataPath, migrated);
                }
            }
            catch (Exception exception)
            {
                RecordLoadErrorLocked(folderName, exception.Message);
                _logger.LogError(exception, "无法加载场景：{Path}", path);
            }
        }

        FinalizeSceneListLocked();
    }

    private void FinalizeSceneListLocked()
    {
        if (_settings.ReadOnly)
        {
            _sceneListLoaded = true;
            return;
        }
        if (_scenes.Count == 0)
        {
            var scene = DefaultSceneFactory.Create("默认", includeTemplateMetadata: true);
            var metadata = SceneMetadata.From(scene);
            WriteSnapshot(scene.SceneId, Serialize(scene), metadata);
            _scenes.Add(scene.SceneId, CreateInfo(scene));
            SchedulePreview(scene.SceneId);
        }

        RestorePreviews();
        var activeId = _settings.Settings.ActiveSceneId ?? Guid.Empty;
        if (!_scenes.ContainsKey(activeId))
        {
            activeId = _scenes.Keys.First();
            _settings.Settings.ActiveSceneId = activeId;
        }

        if (_settings.Settings.LastEditedSceneId is not { } editedId || !_scenes.ContainsKey(editedId))
        {
            _settings.Settings.LastEditedSceneId = activeId;
        }

        _sceneListLoaded = true;
    }

    private IReadOnlyList<SceneInfo> GetOrderedScenesLocked() =>
        _scenes.Values.OrderBy(scene => scene.Name, StringComparer.CurrentCulture).ThenBy(scene => scene.Id).ToArray();

    private void RecordLoadErrorLocked(string folderName, string message)
    {
        if (_loadErrorFolders.Add(folderName))
        {
            _loadErrors.Add($"{folderName}/scene.json：{message}");
        }
    }

    private bool HasSceneEntry(Guid id) =>
        id != Guid.Empty && (_scenes.ContainsKey(id) || _pending.ContainsKey(id) || HasSceneFile(id));

    private bool HasSceneFile(Guid id)
    {
        if (id == Guid.Empty)
        {
            return false;
        }

        try
        {
            return File.Exists(GetPath(id));
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private void RequireScene(Guid id)
    {
        EnsureReady();
        if (_sceneListLoaded && !_settings.ReadOnly)
        {
            if (!_scenes.ContainsKey(id))
            {
                throw new KeyNotFoundException("场景不存在。");
            }

            return;
        }

        if (!HasSceneEntry(id))
        {
            throw new KeyNotFoundException("场景不存在。");
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            FlushPending();
            _disposed = true;
            _saveTimer.Dispose();
        }
    }
}
