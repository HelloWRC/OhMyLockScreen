using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using OhMyLockScreen.Models.Display;
using OhMyLockScreen.Services.Display;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using OhMyLockScreen.Shared.Models.Scene;

namespace OhMyLockScreen.ViewModels;

public sealed record MonitorProfileListItem(Guid Id, string Name, string SummaryText);

public sealed partial class SceneManagerViewModel : ObservableObject
{
    private readonly ISceneService _scenes;
    private readonly ISceneBlobStorageService _blobs;
    private readonly IDisplayTopologyService? _displayTopology;
    private readonly IMonitorSceneBindingService? _monitorBindings;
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

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(SelectedMonitorButtonText),
        nameof(RightToolbarMinWidth),
        nameof(CanRemoveSelectedMonitorScene),
        nameof(RemoveMonitorSceneTooltip),
        nameof(SelectedMonitorSceneId),
        nameof(CanPreviewTargetScene),
        nameof(PreviewButtonTooltip))]
    private bool _isMultiMonitorMode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(SelectedMonitorButtonText),
        nameof(CanRemoveSelectedMonitorScene),
        nameof(RemoveMonitorSceneTooltip),
        nameof(SelectedMonitorSceneId),
        nameof(CanPreviewTargetScene),
        nameof(PreviewButtonTooltip))]
    private MonitorTileItem? _selectedMonitor;

    [ObservableProperty]
    private bool _isMonitorPanelOpen;

    public ObservableCollection<MonitorTileItem> Monitors { get; } = [];
    public ObservableCollection<MonitorProfileListItem> Profiles { get; } = [];
    public ObservableCollection<SceneCardItem> FilteredScenes { get; } = [];

    public bool HasProfiles => Profiles.Count > 0;
    public bool HasNoProfiles => Profiles.Count == 0;

    public string SelectedMonitorButtonText => SelectedMonitor != null
        ? $"显示器 {SelectedMonitor.DisplayIndex}"
        : "显示器";

    public double RightToolbarMinWidth => IsMultiMonitorMode ? 488d : 360d;

    public bool CanRemoveSelectedMonitorScene =>
        IsMultiMonitorMode && SelectedMonitor is { IsPrimary: false, HasBoundScene: true };

    public string RemoveMonitorSceneTooltip =>
        SelectedMonitor?.IsPrimary == true
            ? "主显示器必须保留一个锁屏场景"
            : SelectedMonitor?.HasBoundScene == true
                ? "移除当前显示器绑定的场景"
                : "当前显示器未配置场景";

    public Guid? SelectedMonitorSceneId =>
        IsMultiMonitorMode
            ? SelectedMonitor?.BoundSceneId
            : _scenes.ActiveSceneId;

    public bool CanPreviewTargetScene => _scenes.ActiveSceneId != Guid.Empty;

    public string PreviewButtonTooltip => IsMultiMonitorMode
        ? "预览所有显示器上的锁屏"
        : "预览当前启用的场景";

    public SceneManagerViewModel(ISceneService scenes, ISceneBlobStorageService blobs)
        : this(scenes, blobs, null, null)
    {
    }

    [ActivatorUtilitiesConstructor]
    public SceneManagerViewModel(
        ISceneService scenes,
        ISceneBlobStorageService blobs,
        IDisplayTopologyService? displayTopology,
        IMonitorSceneBindingService? monitorBindings)
    {
        _scenes = scenes;
        _blobs = blobs;
        _displayTopology = displayTopology;
        _monitorBindings = monitorBindings;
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
                RefreshMonitors();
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
                    UpdateMonitorTilesForScene(id);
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
        RefreshMonitors();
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
            UpdateMonitorTilesForScene(id);
        }
    }

    public void RefreshMonitors()
    {
        if (_monitorBindings == null)
        {
            IsMultiMonitorMode = false;
            IsMonitorPanelOpen = false;
            Monitors.Clear();
            SelectedMonitor = null;
            RefreshActiveScene();
            return;
        }

        var monitors = _monitorBindings.GetMonitors();
        var isMulti = monitors.Count > 1;
        IsMultiMonitorMode = isMulti;

        if (!isMulti)
        {
            IsMonitorPanelOpen = false;
            Monitors.Clear();
            SelectedMonitor = null;
            RefreshProfiles();
            RefreshActiveScene();
            return;
        }

        var previousSelectedIdentity = SelectedMonitor?.Monitor.Identity;
        var resolved = _monitorBindings.ResolveAllMonitorScenes(monitors);

        // Preserve existing MonitorTileItem instances by stable match so layout bindings update smoothly.
        var previousTiles = Monitors.ToList();
        var previousMatches = MonitorIdentityMatcher.Match(monitors, previousTiles, static tile => tile.Monitor.Identity);
        var nextTiles = new List<MonitorTileItem>(monitors.Count);

        for (var i = 0; i < monitors.Count; i++)
        {
            var monitor = monitors[i];
            var tile = previousMatches.TryGetValue(i, out var match)
                ? previousTiles[match.ItemIndex]
                : new MonitorTileItem(monitor);
            tile.Monitor = monitor;

            resolved.TryGetValue(monitor.DeviceName, out var sceneId);
            ApplySceneToMonitorTile(tile, sceneId);
            nextTiles.Add(tile);
        }

        Monitors.Clear();
        foreach (var tile in nextTiles)
        {
            Monitors.Add(tile);
        }

        MonitorTileItem? nextSelected = null;
        if (previousSelectedIdentity != null)
        {
            var selectedMatch = MonitorIdentityMatcher.Match(
                monitors,
                new[] { previousSelectedIdentity },
                static id => id);
            if (selectedMatch.Count > 0)
            {
                var matchedMonitorIndex = selectedMatch.Keys.First();
                nextSelected = Monitors[matchedMonitorIndex];
            }
        }

        nextSelected ??= Monitors.FirstOrDefault(static m => m.IsPrimary) ?? Monitors.FirstOrDefault();
        ApplySelectedMonitor(nextSelected);
        RefreshProfiles();
        RefreshActiveScene();
        NotifySelectedMonitorDerivedProperties();
    }

    public void RefreshProfiles()
    {
        Profiles.Clear();
        if (_monitorBindings != null)
        {
            foreach (var profile in _monitorBindings.GetProfiles())
            {
                var boundCount = profile.Bindings.Count(static b => b.SceneId is { } id && id != Guid.Empty);
                var summary = $"{profile.Bindings.Count} 台显示器 · {boundCount} 个场景";
                Profiles.Add(new MonitorProfileListItem(profile.Id, profile.Name, summary));
            }
        }

        OnPropertyChanged(nameof(HasProfiles));
        OnPropertyChanged(nameof(HasNoProfiles));
    }

    public void SelectMonitor(MonitorTileItem monitor)
    {
        if (monitor == null || !Monitors.Contains(monitor))
        {
            return;
        }

        ApplySelectedMonitor(monitor);
        RefreshActiveScene();
        NotifySelectedMonitorDerivedProperties();
    }

    public void SetActive(Guid id)
    {
        if (IsMultiMonitorMode && _monitorBindings != null && SelectedMonitor is { } selected)
        {
            _monitorBindings.SetMonitorScene(selected.Monitor, id);
            RefreshMonitors();
            return;
        }

        _scenes.SetActive(id);
        RefreshActiveScene();
    }

    public void RemoveSelectedMonitorScene()
    {
        if (!IsMultiMonitorMode || _monitorBindings == null || SelectedMonitor is not { IsPrimary: false } selected)
        {
            return;
        }

        _monitorBindings.ClearMonitorScene(selected.Monitor);
        RefreshMonitors();
    }

    public MonitorBindingProfile SaveMonitorProfile(string name, Guid? overwriteProfileId = null)
    {
        if (_monitorBindings == null)
        {
            throw new InvalidOperationException("多显示器绑定服务不可用。");
        }

        var saved = _monitorBindings.SaveProfile(name, overwriteProfileId);
        RefreshProfiles();
        return saved;
    }

    public MonitorProfileLoadResult LoadMonitorProfile(Guid profileId)
    {
        if (_monitorBindings == null)
        {
            throw new InvalidOperationException("多显示器绑定服务不可用。");
        }

        var result = _monitorBindings.LoadProfile(profileId);
        RefreshMonitors();
        return result;
    }

    public void DeleteMonitorProfile(Guid profileId)
    {
        _monitorBindings?.DeleteProfile(profileId);
        RefreshProfiles();
    }

    public IReadOnlyList<string> GetSecondaryMonitorLabelsUsingScene(Guid sceneId)
    {
        if (!IsMultiMonitorMode || sceneId == Guid.Empty)
        {
            return [];
        }

        return Monitors
            .Where(m => !m.IsPrimary && m.BoundSceneId == sceneId)
            .Select(m => $"显示器 {m.DisplayIndex}")
            .ToArray();
    }

    internal void RefreshActiveScene()
    {
        if (!IsMultiMonitorMode)
        {
            foreach (var card in _allItems)
            {
                card.AssignedMonitorBadgeText = string.Empty;
                card.SetActiveActionText = "设为锁屏";
                card.SetDeleteProtection(useExplicitProtection: false, isProtected: false);
            }

            var activeItem = _itemsById.GetValueOrDefault(_scenes.ActiveSceneId);
            if (!ReferenceEquals(_activeItem, activeItem))
            {
                _activeItem?.IsActive = false;
                _activeItem = activeItem;
                _activeItem?.IsActive = true;
            }
            else if (_activeItem != null)
            {
                _activeItem.IsActive = true;
            }

            OnPropertyChanged(nameof(SelectedMonitorSceneId));
            OnPropertyChanged(nameof(CanPreviewTargetScene));
            OnPropertyChanged(nameof(PreviewButtonTooltip));
            return;
        }

        var selectedSceneId = SelectedMonitor?.BoundSceneId;
        var primarySceneId = _monitorBindings?.ResolvePrimarySceneId() ?? _scenes.ActiveSceneId;
        var actionText = SelectedMonitor != null
            ? $"应用到显示器 {SelectedMonitor.DisplayIndex}"
            : "设为锁屏";

        var monitorsByScene = new Dictionary<Guid, List<int>>();
        foreach (var tile in Monitors)
        {
            if (tile.BoundSceneId is { } boundId && boundId != Guid.Empty)
            {
                if (!monitorsByScene.TryGetValue(boundId, out var list))
                {
                    list = [];
                    monitorsByScene[boundId] = list;
                }

                list.Add(tile.DisplayIndex);
            }
        }

        _activeItem = null;
        foreach (var card in _allItems)
        {
            var isSelectedMonitorScene = selectedSceneId is { } sid && sid == card.Id;
            card.IsActive = isSelectedMonitorScene;
            if (isSelectedMonitorScene)
            {
                _activeItem = card;
            }

            card.SetActiveActionText = actionText;
            card.SetDeleteProtection(
                useExplicitProtection: true,
                isProtected: card.Id == primarySceneId || card.Id == _scenes.ActiveSceneId);

            if (monitorsByScene.TryGetValue(card.Id, out var indices) && indices.Count > 0)
            {
                card.AssignedMonitorBadgeText = indices.Count == 1
                    ? $"显示器 {indices[0]}"
                    : $"显示器 {string.Join("、", indices)}";
            }
            else
            {
                card.AssignedMonitorBadgeText = string.Empty;
            }
        }

        NotifySelectedMonitorDerivedProperties();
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
        _monitorBindings?.RemoveBindingsForScene(id);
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

    private void ApplySelectedMonitor(MonitorTileItem? selected)
    {
        foreach (var tile in Monitors)
        {
            tile.IsSelected = ReferenceEquals(tile, selected);
        }

        SelectedMonitor = selected;
    }

    private void ApplySceneToMonitorTile(MonitorTileItem tile, Guid? sceneId)
    {
        if (sceneId is not { } id || id == Guid.Empty)
        {
            tile.BoundSceneId = null;
            tile.BoundSceneName = string.Empty;
            tile.PreviewImageUri = null;
            return;
        }

        tile.BoundSceneId = id;
        if (_itemsById.TryGetValue(id, out var card) && !card.IsLoading)
        {
            tile.BoundSceneName = card.Name;
            tile.PreviewImageUri = card.PreviewImageUri;
        }
        else if (_scenes.TryGetCachedSceneInfo(id) is { } cached)
        {
            tile.BoundSceneName = cached.Name;
            tile.PreviewImageUri = _blobs.GetPreviewImageUri(id, cached.PreviewImageBlobId);
        }
        else
        {
            tile.BoundSceneName = "场景";
            tile.PreviewImageUri = _blobs.GetPreviewImageUri(id, null);
        }
    }

    private void UpdateMonitorTilesForScene(Guid sceneId)
    {
        if (!IsMultiMonitorMode || Monitors.Count == 0)
        {
            return;
        }

        foreach (var tile in Monitors)
        {
            if (tile.BoundSceneId == sceneId)
            {
                ApplySceneToMonitorTile(tile, sceneId);
            }
        }
    }

    private void NotifySelectedMonitorDerivedProperties()
    {
        OnPropertyChanged(nameof(SelectedMonitorButtonText));
        OnPropertyChanged(nameof(CanRemoveSelectedMonitorScene));
        OnPropertyChanged(nameof(RemoveMonitorSceneTooltip));
        OnPropertyChanged(nameof(SelectedMonitorSceneId));
        OnPropertyChanged(nameof(CanPreviewTargetScene));
        OnPropertyChanged(nameof(PreviewButtonTooltip));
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
