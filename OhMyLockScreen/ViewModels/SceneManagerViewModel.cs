using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using OhMyLockScreen.Shared.Models.Scene;

namespace OhMyLockScreen.ViewModels;

public sealed partial class SceneManagerViewModel : ObservableObject
{
    private readonly ISceneService _scenes;
    private readonly ISceneBlobStorageService _blobs;
    private readonly Dictionary<Guid, SceneCardItem> _itemsById = [];
    private List<SceneCardItem> _allItems = [];
    private SceneCardItem? _activeItem;
    private CancellationTokenSource? _refreshCancellation;
    private int _refreshGeneration;

    [ObservableProperty]
    private string _filterText = "";

    [ObservableProperty]
    private bool _isEmpty;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotEnumerating))]
    private bool _isEnumerating;

    public bool IsNotEnumerating => !IsEnumerating;

    [ObservableProperty]
    private string _sceneCountText = "0 个场景";

    public IReadOnlyList<int> SkeletonPlaceholders { get; } = [0, 1, 2, 3, 4, 5];

    [ObservableProperty]
    private string _dialogTitle = "";

    [ObservableProperty]
    private string _dialogName = "";

    [ObservableProperty]
    private string _dialogNameError = "";

    [ObservableProperty]
    private string _dialogMessage = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDialogDetail))]
    private string _dialogDetail = "";

    public bool HasDialogDetail => !string.IsNullOrWhiteSpace(DialogDetail);

    public ObservableCollection<SceneCardItem> FilteredScenes { get; } = [];

    public SceneManagerViewModel(ISceneService scenes, ISceneBlobStorageService blobs)
    {
        _scenes = scenes;
        _blobs = blobs;
    }

    partial void OnFilterTextChanged(string value) => ApplyFilter();

    public void RefreshScenes() => ApplySceneInfos(_scenes.GetScenes());

    public void CancelRefresh()
    {
        _refreshGeneration++;
        var previous = Interlocked.Exchange(ref _refreshCancellation, null);
        if (previous != null)
        {
            previous.Cancel();
            previous.Dispose();
        }
    }

    public async Task RefreshScenesAsync(
        Func<Action, Task>? dispatchToUi = null,
        bool showEnumerationSkeleton = false,
        CancellationToken cancellationToken = default)
    {
        dispatchToUi ??= static action =>
        {
            action();
            return Task.CompletedTask;
        };

        var generation = ++_refreshGeneration;
        var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var previous = Interlocked.Exchange(ref _refreshCancellation, cts);
        if (previous != null)
        {
            previous.Cancel();
            previous.Dispose();
        }

        var token = cts.Token;
        var showingEnumerationSkeleton = false;
        try
        {
            await dispatchToUi(() =>
            {
                if (!IsCurrentRefresh(generation, token))
                {
                    return;
                }

                if (showEnumerationSkeleton || _allItems.Count == 0)
                {
                    showingEnumerationSkeleton = true;
                    IsEnumerating = true;
                    IsEmpty = false;
                    SceneCountText = "正在加载场景…";
                }
            }).ConfigureAwait(false);

            var ids = await _scenes.EnumerateSceneIdsAsync(token).ConfigureAwait(false);
            var pendingLoadIds = new List<Guid>();

            await dispatchToUi(() =>
            {
                if (!IsCurrentRefresh(generation, token))
                {
                    return;
                }

                showingEnumerationSkeleton = false;
                IsEnumerating = false;
                var seen = new HashSet<Guid>(ids.Count);
                var nextAll = new List<SceneCardItem>(ids.Count);

                foreach (var id in ids)
                {
                    if (!seen.Add(id))
                    {
                        continue;
                    }

                    if (!_itemsById.TryGetValue(id, out var item))
                    {
                        item = new SceneCardItem(id);
                        _itemsById.Add(id, item);
                    }

                    if (_scenes.TryGetCachedSceneInfo(id) is { } cached)
                    {
                        ApplyInfo(item, cached);
                        item.IsLoading = false;
                    }
                    else
                    {
                        item.IsLoading = true;
                        pendingLoadIds.Add(id);
                    }

                    nextAll.Add(item);
                }

                foreach (var staleId in _itemsById.Keys.Where(id => !seen.Contains(id)).ToArray())
                {
                    _itemsById.Remove(staleId);
                }

                _allItems = nextAll;
                RefreshActiveScene();
                ApplyFilter();
            }).ConfigureAwait(false);

            if (pendingLoadIds.Count > 0)
            {
                using var throttle = new SemaphoreSlim(Math.Clamp(Environment.ProcessorCount, 2, 4));
                var loadTasks = pendingLoadIds.Select(id => LoadCardAsync(id, generation, throttle, dispatchToUi, token));
                await Task.WhenAll(loadTasks).ConfigureAwait(false);
            }

            await dispatchToUi(() =>
            {
                if (!IsCurrentRefresh(generation, token))
                {
                    return;
                }

                var finalInfos = _scenes.CompleteAsyncSceneListLoad();
                ApplySceneInfos(finalInfos);
            }).ConfigureAwait(false);
        }
        finally
        {
            if (showingEnumerationSkeleton && generation == _refreshGeneration)
            {
                await dispatchToUi(() =>
                {
                    if (generation == _refreshGeneration)
                    {
                        IsEnumerating = false;
                        ApplyFilter();
                    }
                }).ConfigureAwait(false);
            }

            if (ReferenceEquals(Interlocked.CompareExchange(ref _refreshCancellation, null, cts), cts))
            {
                cts.Dispose();
            }
        }
    }

    private async Task LoadCardAsync(
        Guid id,
        int generation,
        SemaphoreSlim throttle,
        Func<Action, Task> dispatchToUi,
        CancellationToken token)
    {
        await throttle.WaitAsync(token).ConfigureAwait(false);
        SceneInfo? info;
        try
        {
            info = await _scenes.LoadSceneInfoAsync(id, token).ConfigureAwait(false);
        }
        finally
        {
            throttle.Release();
        }

        await dispatchToUi(() =>
        {
            if (!IsCurrentRefresh(generation, token))
            {
                return;
            }

            if (info != null)
            {
                if (_itemsById.TryGetValue(id, out var item))
                {
                    ApplyInfo(item, info);
                    item.IsLoading = false;
                    if (!string.IsNullOrWhiteSpace(FilterText))
                    {
                        ApplyFilter();
                    }
                }
            }
            else if (_itemsById.Remove(id, out var failedItem))
            {
                _allItems.Remove(failedItem);
                ApplyFilter();
            }
        }).ConfigureAwait(false);
    }

    private bool IsCurrentRefresh(int generation, CancellationToken token) =>
        generation == _refreshGeneration && !token.IsCancellationRequested;

    private void ApplySceneInfos(IReadOnlyList<SceneInfo> sceneInfos)
    {
        IsEnumerating = false;
        var seen = new HashSet<Guid>(sceneInfos.Count);
        var nextAll = new List<SceneCardItem>(sceneInfos.Count);

        foreach (var info in sceneInfos)
        {
            seen.Add(info.Id);
            if (!_itemsById.TryGetValue(info.Id, out var item))
            {
                item = new SceneCardItem(info.Id);
                _itemsById.Add(info.Id, item);
            }

            ApplyInfo(item, info);
            item.IsLoading = false;
            nextAll.Add(item);
        }

        foreach (var staleId in _itemsById.Keys.Where(id => !seen.Contains(id)).ToArray())
        {
            _itemsById.Remove(staleId);
        }

        _allItems = nextAll;
        RefreshActiveScene();
        ApplyFilter();
    }

    private void ApplyInfo(SceneCardItem item, SceneInfo info)
    {
        item.Name = info.Name;
        item.Description = info.Description;
        item.Author = info.Author;
        item.License = info.License;
        item.PreviewImageBlobId = info.PreviewImageBlobId;
        item.PreviewImageUri = _blobs.GetPreviewImageUri(info.Id, info.PreviewImageBlobId);
    }

    internal void RefreshPreview(Guid id)
    {
        if (_itemsById.TryGetValue(id, out var item))
        {
            item.PreviewImageUri = _blobs.GetPreviewImageUri(id, item.PreviewImageBlobId);
        }
    }

    public void SetActive(Guid id)
    {
        _scenes.SetActive(id);
        RefreshActiveScene();
    }

    internal void RefreshActiveScene()
    {
        var activeItem = _itemsById.GetValueOrDefault(_scenes.ActiveSceneId);
        if (ReferenceEquals(_activeItem, activeItem))
        {
            return;
        }

        _activeItem?.IsActive = false;
        _activeItem = activeItem;
        _activeItem?.IsActive = true;
    }

    public SceneSettings CreateScene(string name)
    {
        var created = _scenes.Create(name);
        RefreshScenes();
        return created;
    }

    public SceneSettings DuplicateScene(Guid id)
    {
        var copy = _scenes.Duplicate(id);
        RefreshScenes();
        return copy;
    }

    public void RenameScene(Guid id, string name)
    {
        var scene = _scenes.Load(id);
        scene.Name = name;
        _scenes.QueueSave(scene);
        _scenes.FlushPending();
        RefreshScenes();
    }

    public void DeleteScene(Guid id)
    {
        _scenes.Delete(id);
        RefreshScenes();
    }

    public Task ExportSceneAsync(Guid id, Stream destination, CancellationToken cancellationToken = default) =>
        _scenes.ExportAsync(id, destination, cancellationToken);

    public async Task<SceneSettings> ImportSceneAsync(Stream source, CancellationToken cancellationToken = default)
    {
        var imported = await _scenes.ImportAsync(source, cancellationToken);
        RefreshScenes();
        return imported;
    }

    private void ApplyFilter()
    {
        var query = FilterText.Trim();
        IReadOnlyList<SceneCardItem> desired = string.IsNullOrEmpty(query)
            ? _allItems
            : _allItems.Where(item => MatchesFilter(item, query)).ToArray();

        var desiredSet = desired.ToHashSet();
        for (var index = FilteredScenes.Count - 1; index >= 0; index--)
        {
            if (!desiredSet.Contains(FilteredScenes[index]))
            {
                FilteredScenes.RemoveAt(index);
            }
        }

        for (var index = 0; index < desired.Count; index++)
        {
            var currentIndex = FilteredScenes.IndexOf(desired[index]);
            if (currentIndex < 0)
            {
                FilteredScenes.Insert(index, desired[index]);
            }
            else if (currentIndex != index)
            {
                FilteredScenes.Move(currentIndex, index);
            }
        }

        IsEmpty = !IsEnumerating && FilteredScenes.Count == 0;
        SceneCountText = IsEnumerating
            ? "正在加载场景…"
            : string.IsNullOrEmpty(query)
                ? $"{_allItems.Count} 个场景"
                : $"{FilteredScenes.Count} / {_allItems.Count} 个场景";
    }

    private static bool MatchesFilter(SceneCardItem item, string query) =>
        !item.IsLoading && (
            item.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)
            || item.Description.Contains(query, StringComparison.CurrentCultureIgnoreCase)
            || item.Author.Contains(query, StringComparison.CurrentCultureIgnoreCase)
            || item.License.Contains(query, StringComparison.CurrentCultureIgnoreCase));
}
