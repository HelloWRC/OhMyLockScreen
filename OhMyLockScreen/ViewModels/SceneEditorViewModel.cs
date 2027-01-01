using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FluentIcons.Common;
using OhMyLockScreen.Shared.Controls.UI;
using OhMyLockScreen.Core.Helpers;
using OhMyLockScreen.Models.Features.Layout;
using OhMyLockScreen.Shared.Abstractions.Models.FeatureHost;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using OhMyLockScreen.Shared.Models.FeatureHost;
using OhMyLockScreen.Shared.Models.Scene;
using OhMyLockScreen.Shared.Services.Scene;
using OhMyLockScreen.Shared.Helpers.Scene;
using Windows.Foundation;
using Windows.UI.Xaml.Controls;
using OhMyLockScreen.Services;
using OhMyLockScreen.Services.Scene;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media;
using OhMyLockScreen.Models.Scene;
using OhMyLockScreen.Models.Features.Appearance;
using OhMyLockScreen.Controls.Components;
using OhMyLockScreen.Shared.Helpers.UI;
using Stretch = Windows.UI.Xaml.Media.Stretch;

namespace OhMyLockScreen.ViewModels;

/// <summary>画布视口变化事件参数。</summary>
public sealed class CanvasViewportChangedEventArgs(bool animate) : EventArgs
{
    public bool Animate { get; } = animate;
}

public sealed partial class SceneEditorViewModel : ObservableObject, IDisposable
{
    private readonly ISceneService _scenes;
    private readonly ISceneBlobStorageService _blobs;
    private readonly SettingsService _settings;
    private readonly ComponentRegistryService _components;
    private readonly IPrimaryDisplayService _primaryDisplay;
    private ObservableSettingsGraph? _graph;
    private readonly Dictionary<object, INode> _settingsNodes = new(ReferenceEqualityComparer.Instance);
    internal IReadOnlyDictionary<object, INode> SettingsNodes => _settingsNodes;
    private object? _pendingSelectionModel;
    private IReadOnlyDictionary<object, bool>? _pendingExpansionStates;
    private bool _updatingTree;
    private bool _syncingMetadata;
    private Size _primaryScreenSize;
    private Size _viewportSize;
    private EditorCanvasResolutionMode _resolutionMode;
    private EditorCanvasResolutionPreset? _selectedResolutionPreset;
    private bool _isAutoZoom = true;
    private double _manualZoom = EditorCanvasViewport.MaxAutoZoom;
    private Point _panOffset;
    [ObservableProperty]
    private SceneSettings? _scene;
    [ObservableProperty]
    private SceneTreeItem? _selectedItem;
    [ObservableProperty]
    private string _saveStatus = "已保存";
    [ObservableProperty]
    private SceneEditorTab _activeTab;
    [ObservableProperty]
    private string _metadataName = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMetadataNameError))]
    private string _metadataNameError = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPreviewImage))]
    private Uri? _previewImageUri;
    [ObservableProperty]
    private bool _isCapturingPreview;
    [ObservableProperty]
    private string _dialogTitle = "";
    [ObservableProperty]
    private string _dialogName = "";
    [ObservableProperty]
    private string _dialogNameError = "";
    [ObservableProperty]
    private SceneSelectionGeometry _selectionGeometry;
    [ObservableProperty]
    private bool _hasSelectionBounds;
    [ObservableProperty]
    private bool _canResizeSelection;
    [ObservableProperty]
    private bool _canEditTransform;
    [ObservableProperty]
    private bool _isScaleFieldFocused;
    [ObservableProperty]
    private bool _isAxisFieldFocused;
    [ObservableProperty]
    private SceneSelectionGeometry _hoverGeometry;
    [ObservableProperty]
    private bool _showHover;
    [ObservableProperty]
    private bool _showAlignmentGuides;
    public ObservableCollection<CanvasGuideLine> AlignmentGuideLines { get; } = [];
    public ObservableCollection<CanvasGuideBadge> AlignmentGuideBadges { get; } = [];
    public ObservableCollection<SceneTreeItem> Roots { get; } = [];
    public IReadOnlyList<ComponentRegisterInfo> Library => _components.Registered;
    public IReadOnlyList<string> LicensePresets { get; } = (string[])
    [
        "CC BY 4.0",
        "CC BY-NC 4.0",
        "CC BY-SA 4.0",
        "CC BY-NC-SA 4.0",
        "CC0 1.0",
        "MIT",
        "保留所有权利"
    ];
    public bool HasPreviewImage => PreviewImageUri != null;
    public bool HasCustomPreviewImage => !string.IsNullOrWhiteSpace(Scene?.PreviewImageBlobId);
    public bool HasMetadataNameError => !string.IsNullOrEmpty(MetadataNameError);
    public object? SelectedModel => SelectedItem?.Model;
    public bool CanEditSelection => SelectedModel is ComponentSettings or LayerSettings;
    internal int? PreferredNestedComponentDepth =>
        SelectedItem is { Model: ComponentSettings, Parent.Model: ComponentSettings } selected
            ? selected.Depth
            : null;
    public bool ShowHome => ActiveTab == SceneEditorTab.Home;
    public bool ShowComponents => ActiveTab == SceneEditorTab.Components;
    public bool ShowBackground => ActiveTab == SceneEditorTab.Background;
    public bool ShowCanvasToolbarControls => ShowComponents;
    public bool IsFixedCanvasActive => ShowComponents && !IsFitResolution;
    public bool CanAdjustZoom => ShowComponents && !IsFitResolution;
    public EditorCanvasResolutionMode ResolutionMode => _resolutionMode;
    public EditorCanvasResolutionPreset? SelectedResolutionPreset => _selectedResolutionPreset;
    public bool IsFitResolution => _resolutionMode == EditorCanvasResolutionMode.Fit;
    public Size? LogicalCanvasSize => _resolutionMode switch
    {
        EditorCanvasResolutionMode.Fit => null,
        EditorCanvasResolutionMode.Preset when _selectedResolutionPreset is { } preset => new Size(preset.Width, preset.Height),
        _ => _primaryScreenSize
    };
    public bool IsAutoZoom => _isAutoZoom;
    public double EffectiveZoom => _resolutionMode == EditorCanvasResolutionMode.Fit
        ? 1.0
        : _isAutoZoom
            ? EditorCanvasViewport.ComputeAutoZoom(_viewportSize, LogicalCanvasSize ?? _primaryScreenSize)
            : _manualZoom;
    public Point PanOffset => _resolutionMode == EditorCanvasResolutionMode.Fit ? default : _panOffset;
    public string ScreenResolutionOptionLabel =>
        EditorCanvasViewport.FormatScreenResolutionLabel((int)_primaryScreenSize.Width, (int)_primaryScreenSize.Height);
    public string ResolutionButtonLabel => _resolutionMode switch
    {
        EditorCanvasResolutionMode.Fit => "适应",
        EditorCanvasResolutionMode.Preset when _selectedResolutionPreset is { } preset => preset.Label,
        _ => ScreenResolutionOptionLabel
    };
    public string ZoomButtonLabel => $"{Math.Round(EffectiveZoom * 100, MidpointRounding.AwayFromZero):0}%";
    public bool ShowSelection => ShowComponents && HasSelectionBounds;
    public bool ShowResizeHandles => ShowSelection && CanResizeSelection;
    public bool ShowTransformHandles => ShowSelection && CanEditTransform;
    public bool ShowPlanarHandles => ShowTransformHandles && !IsAxisFieldFocused;
    public bool ShowAxisHandles => ShowTransformHandles && IsAxisFieldFocused;
    public bool IsScaleHandleMode => ShowTransformHandles && IsScaleFieldFocused;
    public bool ShowCornerHandles => ShowSelection && (CanResizeSelection && !ShowAxisHandles || IsScaleHandleMode);

    public event EventHandler? SelectionChanged;
    internal event EventHandler? SceneOpening;
    internal event EventHandler? SceneOpened;
    internal event Action<IReadOnlySet<object>>? SettingsGraphChanged;
    public event EventHandler? StructureChanged;
    public event EventHandler? InspectorChanged;
    public event EventHandler? NodeStateChanged;
    public event EventHandler? TransformVisualChanged;
    public event EventHandler<CanvasViewportChangedEventArgs>? CanvasViewportChanged;
    public event EventHandler<Exception>? Error;
    public SceneEditorViewModel(
        ISceneService scenes,
        ISceneBlobStorageService blobs,
        SettingsService settings,
        ComponentRegistryService components,
        IPrimaryDisplayService? primaryDisplay = null)
    {
        _scenes = scenes;
        _blobs = blobs;
        _settings = settings;
        _components = components;
        _primaryDisplay = primaryDisplay ?? FallbackPrimaryDisplayService.Instance;
        _primaryScreenSize = QueryPrimaryScreenSize();
        (_resolutionMode, _selectedResolutionPreset) =
            EditorCanvasViewport.ParseResolutionSetting(_settings.Settings.EditorCanvasResolution);
    }

    public void Open(Guid id)
    {
        // Load first so that a corrupt file cannot discard the current editor state.
        var scene = _scenes.Load(id);
        SceneOpening?.Invoke(this, EventArgs.Empty);
        _graph?.Dispose();
        Scene = scene;
        _settings.Settings.LastEditedSceneId = id;
        _graph = ObserveScene(scene);
        SyncMetadataFromScene(scene);
        Roots.Clear();
        var root = CreateTreeItem(scene, null);
        Roots.Add(root);
        SelectedItem = root;
        _isAutoZoom = true;
        _manualZoom = EditorCanvasViewport.MaxAutoZoom;
        _panOffset = default;
        NotifyCanvasViewportChanged();
        RefreshSaveStatus();
        SceneOpened?.Invoke(this, EventArgs.Empty);
    }

    internal void ResumeSceneObservation()
    {
        if (Scene is { } scene)
        {
            _graph ??= ObserveScene(scene);
            SyncMetadataFromScene(scene);
            RefreshSaveStatus();
        }
    }

    private ObservableSettingsGraph ObserveScene(SceneSettings scene) =>
        new(scene, OnSceneChanged, OnTemporaryValueChanged, objects => SettingsGraphChanged?.Invoke(objects), IndexSetting);

    private void IndexSetting(object value, object? parent)
    {
        // 与驱动器共用设置树的遍历规则，覆盖插件的嵌套设置、特性和网格行列。
        if (parent == null)
        {
            _settingsNodes.Clear();
        }
        _settingsNodes[value] = value is SceneSettings or LayerSettings or ComponentSettings
            ? (INode)value : _settingsNodes[parent!];
    }

    internal void SetAlignmentGuides(
        IReadOnlyList<CanvasGuideLine> lines,
        IReadOnlyList<CanvasGuideBadge> badges)
    {
        SyncCollection(AlignmentGuideLines, lines);
        SyncCollection(AlignmentGuideBadges, badges);
        ShowAlignmentGuides = lines.Count > 0 || badges.Count > 0;
    }

    internal void ClearAlignmentGuides()
    {
        if (AlignmentGuideLines.Count > 0)
        {
            AlignmentGuideLines.Clear();
        }

        if (AlignmentGuideBadges.Count > 0)
        {
            AlignmentGuideBadges.Clear();
        }

        ShowAlignmentGuides = false;
    }

    private static void SyncCollection<T>(ObservableCollection<T> target, IReadOnlyList<T> source)
    {
        var common = Math.Min(target.Count, source.Count);
        for (var i = 0; i < common; i++)
        {
            if (!EqualityComparer<T>.Default.Equals(target[i], source[i]))
            {
                target[i] = source[i];
            }
        }

        while (target.Count > source.Count)
        {
            target.RemoveAt(target.Count - 1);
        }

        for (var i = common; i < source.Count; i++)
        {
            target.Add(source[i]);
        }
    }

    public void RefreshSaveStatus()
    {
        SaveStatus = Scene is not { } scene || !_scenes.HasPendingChanges(scene.SceneId)
            ? "已保存"
            : _scenes.GetSaveError(scene.SceneId) != null ? "保存失败" : "正在保存…";
    }

    public void RefreshPreviewImageUri()
    {
        PreviewImageUri = Scene is { } scene
            ? _blobs.GetPreviewImageUri(scene.SceneId, scene.PreviewImageBlobId)
            : null;
        OnPropertyChanged(nameof(HasCustomPreviewImage));
    }

    internal void CommitMetadataName()
    {
        if (Scene == null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(MetadataName))
        {
            _syncingMetadata = true;
            MetadataName = Scene.Name;
            MetadataNameError = "";
            _syncingMetadata = false;
            return;
        }

        var trimmed = MetadataName.Trim();
        if (!string.Equals(MetadataName, trimmed, StringComparison.Ordinal))
        {
            _syncingMetadata = true;
            MetadataName = trimmed;
            _syncingMetadata = false;
        }

        if (!string.Equals(Scene.Name, trimmed, StringComparison.Ordinal))
        {
            Scene.Name = trimmed;
        }
    }

    partial void OnMetadataNameChanged(string value)
    {
        if (_syncingMetadata || Scene == null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(value))
        {
            MetadataNameError = "名称不能为空";
            return;
        }

        MetadataNameError = "";
        if (!string.Equals(Scene.Name, value, StringComparison.Ordinal))
        {
            Scene.Name = value;
        }
    }

    private void SyncMetadataFromScene(SceneSettings scene)
    {
        _syncingMetadata = true;
        MetadataName = scene.Name;
        MetadataNameError = "";
        _syncingMetadata = false;
        RefreshPreviewImageUri();
    }

    partial void OnSelectedItemChanged(SceneTreeItem? oldValue, SceneTreeItem? newValue)
    {
        oldValue?.IsSelected = false;
        newValue?.IsSelected = true;
        HasSelectionBounds = false;
        IsScaleFieldFocused = false;
        IsAxisFieldFocused = false;
        RefreshSelectionCapabilities();
        OnPropertyChanged(nameof(SelectedModel));
        OnPropertyChanged(nameof(CanEditSelection));
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void RefreshSelectionCapabilities()
    {
        var canEditComponent = SelectedItem is { Model: ComponentSettings component, IsEffectivelyVisible: true, IsEffectivelyLocked: false }
            ? component
            : null;
        CanResizeSelection = canEditComponent != null && SceneLayoutEditing.CanEditLayout(canEditComponent);
        CanEditTransform = canEditComponent != null && SceneTransformEditing.CanEditTransform(canEditComponent);
    }

    internal bool CanSelectOnCanvas(object model) =>
        FindItem(model) is { IsEffectivelyVisible: true, IsEffectivelyLocked: false };

    public void Select(object model)
    {
        // TreeView can raise selection events while its nodes are being reconciled.
        if (_updatingTree)
        {
            return;
        }

        var item = FindItem(model);
        if (item != null)
        {
            SelectedItem = item;
        }
    }

    internal SceneTreeItem? FindItem(object model) => Flatten(Roots).FirstOrDefault(item => ReferenceEquals(item.Model, model));

    internal IReadOnlyList<SceneTreeItem> GetAllItems() => Flatten(Roots).ToArray();

    internal void RebuildTree()
    {
        if (Scene == null)
        {
            return;
        }

        var expanded = Flatten(Roots)
            .Where(item => item.IsExpanded)
            .Select(item => item.Model)
            .ToHashSet(ReferenceEqualityComparer.Instance);
        var selected = SelectedModel;
        Roots.Clear();
        var root = CreateTreeItem(Scene, null, expanded);
        Roots.Add(root);
        SelectedItem = selected == null
            ? root
            : Flatten(Roots).FirstOrDefault(item => ReferenceEquals(item.Model, selected)) ?? root;
        StructureChanged?.Invoke(this, EventArgs.Empty);
    }

    internal SceneTreeItem? GetCanvasLayer(object? movingModel)
    {
        var anchor = (movingModel == null ? null : FindItem(movingModel)) ?? SelectedItem;
        for (var item = anchor; item != null; item = item.Parent)
        {
            if (item.Model is LayerSettings)
            {
                return item;
            }
        }

        return Flatten(Roots).FirstOrDefault(item => item.Model is LayerSettings && item.IsEffectivelyVisible && !item.IsEffectivelyLocked)
            ?? Flatten(Roots).FirstOrDefault(item => item.Model is LayerSettings);
    }

    internal static bool IsInCanvasLayer(SceneTreeItem item, SceneTreeItem layer)
    {
        for (var current = item; current != null; current = current.Parent)
        {
            if (ReferenceEquals(current, layer))
            {
                return true;
            }
        }

        return false;
    }

    private void OnTemporaryValueChanged(object sender, string? property)
    {
        if (sender is TransformSettingsBase or CameraFeatureSettings)
        {
            TransformVisualChanged?.Invoke(this, EventArgs.Empty);
        }
        else if (sender is LayerSettings or ComponentSettings or FeatureInfo &&
                 property is nameof(LayerSettings.IsVisible) or nameof(LayerSettings.IsLocked) or nameof(FeatureInfo.IsEnabled))
        {
            RefreshSceneState(sender, property);
        }
    }

    private void OnSceneChanged(object sender, string? property, bool collectionChanged)
    {
        RefreshSceneState(sender, property);
        if (Scene == null)
        {
            return;
        }

        try
        {
            _scenes.QueueSave(Scene);
            RefreshSaveStatus();
        }
        catch (Exception exception)
        {
            SaveStatus = "保存失败";
            Error?.Invoke(this, exception);
        }
    }

    private void RefreshSceneState(object sender, string? property)
    {
        if (Scene == null)
        {
            return;
        }

        var previousSelection = SelectedItem;
        var structureChanged = false;
        var nodeStateChanged = false;
        var wasUpdatingTree = _updatingTree;
        _updatingTree = true;
        try
        {
            foreach (var node in Flatten(Roots).ToArray())
            {
                var children = SceneHierarchyEditing.GetChildren(node.Model);
                if (ReferenceEquals(sender, children) || ReferenceEquals(sender, node.Model) && property is "Layers" or "Children" or "Settings" || node.Model is ComponentSettings component && ReferenceEquals(sender, component.Settings) && property == "Children")
                {
                    structureChanged |= ReconcileChildren(node, children?.Cast<object>() ?? []);
                }

                if (ReferenceEquals(sender, node.Model))
                {
                    if (property == "Name")
                    {
                        node.RefreshTitle();
                    }

                    if (string.IsNullOrEmpty(property)
                        || property is nameof(LayerSettings.IsVisible) or nameof(LayerSettings.IsLocked))
                    {
                        node.RefreshNodeState();
                        nodeStateChanged = true;
                    }
                }
            }
        }
        finally
        {
            _updatingTree = wasUpdatingTree;
        }

        if (structureChanged)
        {
            var selection = _pendingSelectionModel is { } selectedModel
                ? Flatten(Roots).FirstOrDefault(item => ReferenceEquals(item.Model, selectedModel))
                : previousSelection;
            if (_pendingSelectionModel == null)
            {
                var nodes = Flatten(Roots).ToHashSet();
                while (selection != null && !nodes.Contains(selection))
                {
                    selection = selection.Parent;
                }
            }

            if (selection != null)
            {
                SelectedItem = selection;
            }
            else if (_pendingSelectionModel == null)
            {
                SelectedItem = Roots.FirstOrDefault();
            }

            StructureChanged?.Invoke(this, EventArgs.Empty);
        }

        if (nodeStateChanged || structureChanged)
        {
            RefreshSelectionCapabilities();
        }

        if (nodeStateChanged)
        {
            NodeStateChanged?.Invoke(this, EventArgs.Empty);
        }

        var selectedFeatures = (SelectedModel as IFeatureContainer)?.Features;
        if (ReferenceEquals(sender, selectedFeatures)
            || ReferenceEquals(sender, SelectedModel) && property is "Features" or "Settings"
            || sender is FeatureInfo info && selectedFeatures?.Contains(info) == true && property is "Id" or "Settings" or nameof(FeatureInfo.IsEnabled))
        {
            RefreshSelectionCapabilities();
            InspectorChanged?.Invoke(this, EventArgs.Empty);
        }

        if (sender is TransformSettingsBase or CameraFeatureSettings)
        {
            TransformVisualChanged?.Invoke(this, EventArgs.Empty);
        }

        if (ReferenceEquals(sender, Scene))
        {
            if (property is null or nameof(SceneSettings.Name)
                && !string.Equals(MetadataName, Scene.Name, StringComparison.Ordinal)
                && !string.IsNullOrWhiteSpace(Scene.Name))
            {
                _syncingMetadata = true;
                MetadataName = Scene.Name;
                MetadataNameError = "";
                _syncingMetadata = false;
            }

            if (property is null or nameof(SceneSettings.PreviewImageBlobId))
            {
                RefreshPreviewImageUri();
            }
        }
    }

    private SceneTreeItem CreateTreeItem(
        object model,
        SceneTreeItem? parent,
        IReadOnlySet<object>? expanded = null)
    {
        var item = new SceneTreeItem(model, parent, _components);
        if (expanded != null)
        {
            item.IsExpanded = expanded.Contains(model);
        }
        else if (_pendingExpansionStates?.TryGetValue(model, out var isExpanded) == true)
        {
            item.IsExpanded = isExpanded;
        }

        ReconcileChildren(item, SceneHierarchyEditing.GetChildren(model)?.Cast<object>() ?? [], expanded);
        return item;
    }

    private bool ReconcileChildren(
        SceneTreeItem parent,
        IEnumerable<object> models,
        IReadOnlySet<object>? expanded = null)
    {
        var existing = parent.Children.ToList();
        var desired = new List<SceneTreeItem>();
        foreach (var model in models)
        {
            var item = existing.FirstOrDefault(node => ReferenceEquals(node.Model, model));
            if (item != null)
            {
                existing.Remove(item);
            }

            desired.Add(item ?? CreateTreeItem(model, parent, expanded));
        }

        var changed = existing.Count != 0;
        foreach (var removed in existing)
        {
            parent.Children.Remove(removed);
        }

        for (var index = 0; index < desired.Count; index++)
        {
            var current = parent.Children.IndexOf(desired[index]);
            if (current < 0)
            {
                parent.Children.Insert(index, desired[index]);
                changed = true;
            }
            else if (current != index)
            {
                // WinUI 2 TreeView ignores Move notifications. Keep its native nodes
                // in the same order so later removals target the correct component.
                parent.Children.RemoveAt(current);
                parent.Children.Insert(index, desired[index]);
                changed = true;
            }
        }

        return changed;
    }

    partial void OnActiveTabChanged(SceneEditorTab value)
    {
        AddComponentCommand.NotifyCanExecuteChanged();
        RefreshViewProperties();
    }

    private void RefreshViewProperties()
    {
        OnPropertyChanged(nameof(ShowHome));
        OnPropertyChanged(nameof(ShowComponents));
        OnPropertyChanged(nameof(ShowBackground));
        OnPropertyChanged(nameof(ShowCanvasToolbarControls));
        OnPropertyChanged(nameof(IsFixedCanvasActive));
        OnPropertyChanged(nameof(CanAdjustZoom));
        RefreshSelectionVisibility();
        NotifyCanvasViewportChanged();
    }

    public void RefreshPrimaryScreenSize()
    {
        var next = QueryPrimaryScreenSize();
        if (next == _primaryScreenSize)
        {
            return;
        }

        _primaryScreenSize = next;
        if (_resolutionMode == EditorCanvasResolutionMode.Screen && !_isAutoZoom)
        {
            _panOffset = EditorCanvasViewport.ClampPan(_panOffset, _viewportSize, _primaryScreenSize, EffectiveZoom);
        }

        OnPropertyChanged(nameof(ScreenResolutionOptionLabel));
        NotifyCanvasViewportChanged();
    }

    public void SelectFitResolution() =>
        ApplyResolutionSelection(EditorCanvasResolutionMode.Fit, null);

    public void SelectScreenResolution() =>
        ApplyResolutionSelection(EditorCanvasResolutionMode.Screen, null);

    public void SelectResolutionPreset(EditorCanvasResolutionPreset preset) =>
        ApplyResolutionSelection(EditorCanvasResolutionMode.Preset, preset);

    public void SelectResolutionPresetById(string? id)
    {
        if (EditorCanvasViewport.FindPresetById(id) is { } preset)
        {
            ApplyResolutionSelection(EditorCanvasResolutionMode.Preset, preset);
        }
    }

    public void SelectAutoZoom(bool animate = false)
    {
        if (!CanAdjustZoom || (_isAutoZoom && _panOffset == default))
        {
            return;
        }

        _isAutoZoom = true;
        _manualZoom = EditorCanvasViewport.MaxAutoZoom;
        _panOffset = default;
        NotifyCanvasViewportChanged(animate);
    }

    public void SelectZoomPreset(double zoom, bool animate = false)
    {
        if (!CanAdjustZoom)
        {
            return;
        }

        ZoomAtPoint(zoom, new Point(_viewportSize.Width * 0.5, _viewportSize.Height * 0.5), animate);
    }

    public void ResetZoom(bool animate = false) => SelectAutoZoom(animate);

    public void ZoomIn(bool animate = false)
    {
        if (!CanAdjustZoom)
        {
            return;
        }

        SelectZoomPreset(EditorCanvasViewport.StepZoomIn(EffectiveZoom), animate);
    }

    public void ZoomOut(bool animate = false)
    {
        if (!CanAdjustZoom)
        {
            return;
        }

        SelectZoomPreset(EditorCanvasViewport.StepZoomOut(EffectiveZoom), animate);
    }

    public void ZoomAtPoint(double targetZoom, Point anchorInViewport, bool animate = false)
    {
        if (!CanAdjustZoom)
        {
            return;
        }

        var canvasSize = LogicalCanvasSize ?? _primaryScreenSize;
        var (nextZoom, nextPan) = EditorCanvasViewport.ZoomAroundPoint(
            EffectiveZoom,
            targetZoom,
            _panOffset,
            anchorInViewport,
            _viewportSize,
            canvasSize);
        if (!_isAutoZoom && Math.Abs(_manualZoom - nextZoom) < 1e-9 && _panOffset == nextPan)
        {
            return;
        }

        _isAutoZoom = false;
        _manualZoom = nextZoom;
        _panOffset = nextPan;
        NotifyCanvasViewportChanged(animate);
    }

    public void PanBy(double deltaX, double deltaY, bool animate = false)
    {
        if (!CanAdjustZoom || !double.IsFinite(deltaX) || !double.IsFinite(deltaY))
        {
            return;
        }

        var canvasSize = LogicalCanvasSize ?? _primaryScreenSize;
        var raw = new Point(_panOffset.X + deltaX, _panOffset.Y + deltaY);
        var clamped = EditorCanvasViewport.ClampPan(raw, _viewportSize, canvasSize, EffectiveZoom);
        if (clamped == _panOffset)
        {
            return;
        }

        _panOffset = clamped;
        NotifyCanvasViewportChanged(animate);
    }

    public void SetViewportSize(Size viewportSize)
    {
        var width = double.IsFinite(viewportSize.Width) && viewportSize.Width > 0 ? viewportSize.Width : 0;
        var height = double.IsFinite(viewportSize.Height) && viewportSize.Height > 0 ? viewportSize.Height : 0;
        var sanitized = new Size(width, height);
        if (sanitized == _viewportSize)
        {
            return;
        }

        _viewportSize = sanitized;
        if (_resolutionMode != EditorCanvasResolutionMode.Fit)
        {
            _panOffset = EditorCanvasViewport.ClampPan(
                _panOffset,
                _viewportSize,
                LogicalCanvasSize ?? _primaryScreenSize,
                EffectiveZoom);
        }

        NotifyCanvasViewportChanged();
    }

    private void ApplyResolutionSelection(EditorCanvasResolutionMode mode, EditorCanvasResolutionPreset? preset)
    {
        if (_resolutionMode == mode && Equals(_selectedResolutionPreset, preset))
        {
            return;
        }

        _resolutionMode = mode;
        _selectedResolutionPreset = preset;
        _panOffset = default;
        _settings.Settings.EditorCanvasResolution = EditorCanvasViewport.FormatResolutionSetting(mode, preset);
        NotifyCanvasViewportChanged();
    }

    private void NotifyCanvasViewportChanged(bool animate = false)
    {
        OnPropertyChanged(nameof(ResolutionMode));
        OnPropertyChanged(nameof(SelectedResolutionPreset));
        OnPropertyChanged(nameof(IsFitResolution));
        OnPropertyChanged(nameof(IsFixedCanvasActive));
        OnPropertyChanged(nameof(CanAdjustZoom));
        OnPropertyChanged(nameof(LogicalCanvasSize));
        OnPropertyChanged(nameof(IsAutoZoom));
        OnPropertyChanged(nameof(EffectiveZoom));
        OnPropertyChanged(nameof(PanOffset));
        OnPropertyChanged(nameof(ResolutionButtonLabel));
        OnPropertyChanged(nameof(ZoomButtonLabel));
        CanvasViewportChanged?.Invoke(this, new CanvasViewportChangedEventArgs(animate));
    }

    private Size QueryPrimaryScreenSize()
    {
        try
        {
            var (width, height) = _primaryDisplay.GetPrimaryLogicalResolution();
            if (width > 0 && height > 0)
            {
                return new Size(width, height);
            }
        }
        catch
        {
        }

        return new Size(EditorCanvasViewport.DefaultPrimaryWidth, EditorCanvasViewport.DefaultPrimaryHeight);
    }

    private sealed class FallbackPrimaryDisplayService : IPrimaryDisplayService
    {
        internal static FallbackPrimaryDisplayService Instance { get; } = new();

        public (int Width, int Height) GetPrimaryLogicalResolution() =>
            (EditorCanvasViewport.DefaultPrimaryWidth, EditorCanvasViewport.DefaultPrimaryHeight);
    }

    partial void OnHasSelectionBoundsChanged(bool value) => RefreshSelectionVisibility();
    partial void OnCanResizeSelectionChanged(bool value) => RefreshSelectionVisibility();
    partial void OnCanEditTransformChanged(bool value) => RefreshSelectionVisibility();
    partial void OnIsScaleFieldFocusedChanged(bool value) => RefreshSelectionVisibility();
    partial void OnIsAxisFieldFocusedChanged(bool value) => RefreshSelectionVisibility();
    private void RefreshSelectionVisibility()
    {
        OnPropertyChanged(nameof(ShowSelection));
        OnPropertyChanged(nameof(ShowResizeHandles));
        OnPropertyChanged(nameof(ShowTransformHandles));
        OnPropertyChanged(nameof(ShowPlanarHandles));
        OnPropertyChanged(nameof(ShowAxisHandles));
        OnPropertyChanged(nameof(IsScaleHandleMode));
        OnPropertyChanged(nameof(ShowCornerHandles));
    }

    private bool CanAddComponent(ComponentRegisterInfo? info) => ShowComponents && info != null;
    [RelayCommand(CanExecute = nameof(CanAddComponent))]
    public void AddComponent(ComponentRegisterInfo info)
    {
        if (Scene == null)
        {
            return;
        }

        var parent = SelectedItem;
        if (parent?.Model is ComponentSettings { Settings: not IComponentContainerSettings })
        {
            parent = parent.Parent;
        }

        if (parent?.Model is not LayerSettings and not ComponentSettings { Settings: IComponentContainerSettings })
        {
            if (Scene.Layers.Count == 0)
            {
                AddLayer();
            }

            parent = Flatten(Roots).FirstOrDefault(item => ReferenceEquals(item.Model, Scene.Layers[0]));
        }

        if (parent != null)
        {
            AddComponent(info, parent, SceneHierarchyEditing.GetChildren(parent.Model)?.Count ?? 0);
        }
    }

    internal ComponentSettings? AddComponent(ComponentRegisterInfo info, SceneTreeItem parent, int index)
    {
        if (Scene == null || !SceneHierarchyEditing.Contains(Scene, parent.Model)
            || SceneHierarchyEditing.GetChildren(parent.Model) is not { } children)
        {
            return null;
        }

        var component = CreateComponent(info);
        if (!SceneHierarchyEditing.CanAccept(parent.Model, component))
        {
            return null;
        }

        children.Insert(Math.Clamp(index, 0, children.Count), component);
        Select(component);
        return component;
    }

    private static ComponentSettings CreateComponent(ComponentRegisterInfo info)
    {
        var component = info.CreateSettings();
        if (!component.Features.Any(feature => feature.Id == "omls.features.layout.layout"))
        {
            component.Features.Add(new FeatureInfo
            {
                Id = "omls.features.layout.layout",
                Settings = new LayoutFeatureSettings
                {
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            });
        }
        return component;
    }

    internal ComponentSettings? AddImageComponent(string name, string blobId, int width, int height, object parentModel, int index)
    {
        if (Scene == null || FindItem(parentModel) == null)
        {
            return null;
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        var info = _components.Find(ContainerComponent.Id)
            ?? throw new InvalidOperationException("布局容器未注册。");
        var component = CreateComponent(info);
        component.Name = name;
        var layout = SceneLayoutEditing.GetLayout(component, create: true)!;
        layout.Width = width;
        layout.Height = height;
        layout.IsAutoWidth = false;
        layout.IsAutoHeight = false;
        var background = new ImageBrush { Stretch = Stretch.Uniform };
        SceneImageBrush.SetBlobId(background, blobId);
        component.Features.Add(new FeatureInfo
        {
            Id = "omls.features.appearance.background",
            Settings = new BackgroundFeatureSettings
            {
                Background = background
            }
        });

        if (ReferenceEquals(parentModel, Scene))
        {
            if (Scene.Layers.Count == 0)
            {
                AddLayer();
            }

            parentModel = Scene.Layers[0];
        }

        if (!SceneHierarchyEditing.CanAccept(parentModel, component)
            || SceneHierarchyEditing.GetChildren(parentModel) is not { } children)
        {
            return null;
        }

        children.Insert(Math.Clamp(index, 0, children.Count), component);
        Select(component);
        return component;
    }

    internal bool MoveItem(SceneTreeItem item, SceneTreeItem parent, int index)
    {
        if (Scene == null || item.Parent is not { } sourceParent
            || !SceneHierarchyEditing.Contains(Scene, sourceParent.Model)
            || !SceneHierarchyEditing.Contains(Scene, parent.Model)
            || SceneHierarchyEditing.GetChildren(sourceParent.Model) is not { } source
            || !source.Contains(item.Model))
        {
            return false;
        }

        var subtree = Flatten([item]).ToArray();
        var previousSelectionModel = _pendingSelectionModel;
        var previousExpansionStates = _pendingExpansionStates;
        _pendingSelectionModel = subtree.Contains(SelectedItem) ? SelectedModel : null;
        _pendingExpansionStates = subtree.ToDictionary(node => node.Model, node => node.IsExpanded, ReferenceEqualityComparer.Instance);
        try
        {
            var moved = ReferenceEquals(sourceParent.Model, parent.Model)
                ? MoveInPlace(item.Model, parent.Model, index)
                : SceneHierarchyEditing.TryMove(item.Model, sourceParent.Model, parent.Model, index);
            if (moved && _pendingSelectionModel != null)
            {
                Select(_pendingSelectionModel);
            }

            return moved;
        }
        finally
        {
            _pendingSelectionModel = previousSelectionModel;
            _pendingExpansionStates = previousExpansionStates;
        }
    }

    private static bool MoveInPlace(object model, object parent, int index) => (model, parent) switch
    {
        (LayerSettings layer, SceneSettings scene) => SceneHierarchyEditing.TryMove(scene.Layers, layer, index),
        (ComponentSettings component, LayerSettings layer) => SceneHierarchyEditing.TryMove(layer.Children, component, index),
        (ComponentSettings component, ComponentSettings { Settings: IComponentContainerSettings container }) => SceneHierarchyEditing.TryMove(container.Children, component, index),
        _ => false
    };

    public void AddLayer()
    {
        if (Scene == null)
        {
            return;
        }

        var layer = new LayerSettings
        {
            Name = $"图层 {Scene.Layers.Count + 1}",
            Kind = LayoutKind.Grid
        };
        Scene.Layers.Add(layer);
        Select(layer);
    }

    public void DeleteSelection()
    {
        if (SelectedItem is not { Parent: { } parent } selected)
        {
            return;
        }

        var index = parent.Children.IndexOf(selected);
        SelectedItem = index > 0 ? parent.Children[index - 1] : parent;
        switch (selected.Model)
        {
            case LayerSettings layer:
                Scene?.Layers.Remove(layer);
                break;
            case ComponentSettings component:
                SceneHierarchyEditing.GetChildren(parent.Model)?.Remove(component);
                break;
        }
    }

    public void MoveSelection(int direction)
    {
        if (SelectedItem is not { Parent: { } parent } item)
        {
            return;
        }

        var children = SceneHierarchyEditing.GetChildren(parent.Model);
        var current = children?.IndexOf(item.Model) ?? -1;
        if (children != null && current >= 0)
        {
            var target = current + direction;
            if (target >= 0 && target < children.Count)
            {
                MoveItem(item, parent, target);
            }
        }
    }

    public void MoveSelectionTo(int index)
    {
        if (SelectedItem is not { Parent: { } parent } item || SceneHierarchyEditing.GetChildren(parent.Model) is not { } children)
        {
            return;
        }

        var current = children.IndexOf(item.Model);
        index = Math.Clamp(index, 0, children.Count - 1);
        if (current >= 0 && current != index)
        {
            MoveItem(item, parent, index);
        }
    }

    public LayoutFeatureSettings? GetLayout(bool create)
        => SceneLayoutEditing.GetLayout(SelectedModel as IFeatureContainer, create);

    public TransformSettingsBase? GetTransform(bool prefer3D = false)
    {
        var container = SelectedModel as IFeatureContainer;
        var projection = SceneTransformEditing.GetProjection(container);
        return prefer3D && projection != null ? projection : SceneTransformEditing.GetTransform(container) ?? projection;
    }

    public void Dispose()
    {
        _graph?.Dispose();
        _graph = null;
        _settingsNodes.Clear();
        _scenes.FlushPending();
    }

    private static IEnumerable<SceneTreeItem> Flatten(IEnumerable<SceneTreeItem> items)
    {
        foreach (var item in items)
        {
            yield return item;
            foreach (var child in Flatten(item.Children))
            {
                yield return child;
            }
        }
    }

}

public sealed partial class SceneTreeItem(object model, SceneTreeItem? parent, ComponentRegistryService components) : ObservableObject
{
    public bool IsSelected
    {
        get;
        internal set => SetProperty(ref field, value);
    }

    [ObservableProperty]
    private bool _isExpanded = true;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowActionButtons))]
    [NotifyPropertyChangedFor(nameof(ShowLockButton))]
    [NotifyPropertyChangedFor(nameof(ContentColumnSpan))]
    [NotifyPropertyChangedFor(nameof(LockButtonOpacity))]
    [NotifyPropertyChangedFor(nameof(IsVisibilityButtonInteractive))]
    [NotifyPropertyChangedFor(nameof(VisibilityButtonOpacity))]
    private bool _isPointerOver;

    public object Model { get; } = model;
    public SceneTreeItem? Parent { get; } = parent;
    public int Depth => Parent == null ? 0 : Parent.Depth + 1;
    public ObservableCollection<SceneTreeItem> Children { get; } = [];
    public bool CanToggleState => Model is LayerSettings or ComponentSettings;

    public bool IsLocked
    {
        get => Model switch
        {
            LayerSettings layer => layer.BaseValues.IsLocked,
            ComponentSettings component => component.BaseValues.IsLocked,
            _ => false
        };
        set
        {
            switch (Model)
            {
                case LayerSettings layer:
                    layer.BaseValues.IsLocked = value;
                    break;
                case ComponentSettings component:
                    component.BaseValues.IsLocked = value;
                    break;
            }
        }
    }

    public bool IsVisible
    {
        get => Model switch
        {
            LayerSettings layer => layer.BaseValues.IsVisible,
            ComponentSettings component => component.BaseValues.IsVisible,
            _ => true
        };
        set
        {
            switch (Model)
            {
                case LayerSettings layer:
                    layer.BaseValues.IsVisible = value;
                    break;
                case ComponentSettings component:
                    component.BaseValues.IsVisible = value;
                    break;
            }
        }
    }

    public bool IsHidden
    {
        get => !IsVisible;
        set => IsVisible = !value;
    }

    // 树上的编辑按钮反映基础值，画布命中还需考虑当前生效的值与父节点。
    public bool IsEffectivelyLocked => Model is LayerSettings { IsLocked: true } or ComponentSettings { IsLocked: true }
        || Parent?.IsEffectivelyLocked == true;
    public bool IsEffectivelyHidden => Model is LayerSettings { IsVisible: false } or ComponentSettings { IsVisible: false }
        || Parent?.IsEffectivelyHidden == true;
    public bool IsEffectivelyVisible => !IsEffectivelyHidden;
    public double ContentOpacity => IsEffectivelyHidden ? 0.45 : 1.0;
    public bool ShowActionButtons => CanToggleState && (IsPointerOver || IsLocked || IsHidden);
    public bool ShowLockButton => CanToggleState && (IsPointerOver || IsLocked);
    public int ContentColumnSpan => ShowLockButton ? 1 : ShowActionButtons ? 2 : 3;
    public double LockButtonOpacity => ShowLockButton ? 1.0 : 0.0;
    public bool IsVisibilityButtonInteractive => CanToggleState && (IsPointerOver || IsHidden);
    public double VisibilityButtonOpacity => IsVisibilityButtonInteractive ? 1.0 : 0.0;
    public Icon LockIcon => IsLocked ? Icon.LockClosed : Icon.LockOpen;
    public Icon VisibilityIcon => IsHidden ? Icon.EyeOff : Icon.Eye;
    public string LockToolTip => IsLocked ? "解锁" : "锁定";
    public string VisibilityToolTip => IsHidden ? "显示" : "隐藏";

    public string Title => Model switch
    {
        SceneSettings scene => scene.Name,
        LayerSettings layer => string.IsNullOrWhiteSpace(layer.BaseValues.Name) ? "图层" : layer.BaseValues.Name,
        ComponentSettings component when component.HasMissingSettings || components.Find(component.Id) == null =>
            $"[缺少插件] {(string.IsNullOrWhiteSpace(component.BaseValues.Name) ? component.Id : component.BaseValues.Name)}",
        ComponentSettings component => string.IsNullOrWhiteSpace(component.BaseValues.Name)
            ? $"[{components.Find(component.Id)?.Name}]" : component.BaseValues.Name,
        _ => ""
    };
    public FontIconSource? IconSource => Model switch
    {
        ComponentSettings component => components.Find(component.Id)?.IconSource,
        _ => new ViewFluentIconSource
        {
            Icon = Model is LayerSettings ? Icon.Layer : Icon.Image,
            IconSize = IconSize.Resizable,
            FontSize = 16
        }
    };

    internal void RefreshTitle()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(IconSource));
    }

    internal void RefreshNodeState()
    {
        OnPropertyChanged(nameof(IsLocked));
        OnPropertyChanged(nameof(IsVisible));
        OnPropertyChanged(nameof(IsHidden));
        OnPropertyChanged(nameof(ShowActionButtons));
        OnPropertyChanged(nameof(ShowLockButton));
        OnPropertyChanged(nameof(ContentColumnSpan));
        OnPropertyChanged(nameof(LockButtonOpacity));
        OnPropertyChanged(nameof(IsVisibilityButtonInteractive));
        OnPropertyChanged(nameof(VisibilityButtonOpacity));
        OnPropertyChanged(nameof(LockIcon));
        OnPropertyChanged(nameof(VisibilityIcon));
        OnPropertyChanged(nameof(LockToolTip));
        OnPropertyChanged(nameof(VisibilityToolTip));
        RefreshInheritedState();
    }

    internal void RefreshInheritedState()
    {
        OnPropertyChanged(nameof(IsEffectivelyLocked));
        OnPropertyChanged(nameof(IsEffectivelyHidden));
        OnPropertyChanged(nameof(IsEffectivelyVisible));
        OnPropertyChanged(nameof(ContentOpacity));
        foreach (var child in Children)
        {
            child.RefreshInheritedState();
        }
    }
}

public enum SceneEditorTab
{
    Home,
    Components,
    Background
}

public readonly record struct SceneSelectionGeometry(
    double X,
    double Y,
    double Width,
    double Height,
    Point TopLeft,
    Point TopRight,
    Point BottomRight,
    Point BottomLeft,
    Point Origin,
    Point RotationStemStart,
    Point RotationHandle)
{
    public const double HandleHalfSize = 12;
    public const double RotationHandleOffset = 28;

    public SceneSelectionGeometry(double x, double y, double width, double height)
        : this(
            x,
            y,
            width,
            height,
            new Point(x, y),
            new Point(x + width, y),
            new Point(x + width, y + height),
            new Point(x, y + height),
            new Point(x + width / 2, y + height / 2),
            new Point(x + width / 2, y),
            new Point(x + width / 2, y - RotationHandleOffset))
    {
    }

    public double HandleLeft => X - HandleHalfSize;
    public double HandleTop => Y - HandleHalfSize;
    public double HandleRight => X + Width - HandleHalfSize;
    public double HandleBottom => Y + Height - HandleHalfSize;

    public double TopLeftHandleX => TopLeft.X - HandleHalfSize;
    public double TopLeftHandleY => TopLeft.Y - HandleHalfSize;
    public double TopRightHandleX => TopRight.X - HandleHalfSize;
    public double TopRightHandleY => TopRight.Y - HandleHalfSize;
    public double BottomLeftHandleX => BottomLeft.X - HandleHalfSize;
    public double BottomLeftHandleY => BottomLeft.Y - HandleHalfSize;
    public double BottomRightHandleX => BottomRight.X - HandleHalfSize;
    public double BottomRightHandleY => BottomRight.Y - HandleHalfSize;

    public double OriginHandleX => Origin.X - HandleHalfSize;
    public double OriginHandleY => Origin.Y - HandleHalfSize;

    public double RotationStemStartX => RotationStemStart.X;
    public double RotationStemStartY => RotationStemStart.Y;
    public double RotationHandleCenterX => RotationHandle.X;
    public double RotationHandleCenterY => RotationHandle.Y;
    public double RotationHandleX => RotationHandle.X - HandleHalfSize;
    public double RotationHandleY => RotationHandle.Y - HandleHalfSize;
}

public sealed record CanvasGuideLine(
    double X1,
    double Y1,
    double X2,
    double Y2);

public sealed record CanvasGuideBadge(
    double BoxLeft,
    double BoxTop,
    string Label)
{
    public const double ContainerWidth = 80;
    public const double ContainerHeight = 20;
}

public sealed class InspectorSection : ObservableObject, IDisposable
{
    private IFeatureContainer? _owner;
    private bool _disposed;

    public InspectorSection(string title, UserControl? editor, object model, object? settings, IFeatureContainer? owner = null, FeatureInfo? feature = null)
    {
        Title = title;
        Editor = editor;
        Model = model;
        Settings = settings;
        Feature = feature;
        IsExpanded = IsFeatureEnabled;
        _owner = owner;
        RemoveCommand = new RelayCommand(RemoveFeature);
        ToggleEnabledCommand = new RelayCommand(ToggleEnabled);
        if (Feature != null)
        {
            Feature.BaseValues.PropertyChanged += OnFeaturePropertyChanged;
        }
    }

    public string Title
    {
        get;
    }
    public UserControl? Editor
    {
        get;
        private set => SetProperty(ref field, value);
    }
    public object Model { get; private set; }
    public object? Settings { get; private set; }
    public FeatureInfo? Feature { get; private set; }
    public bool CanRemove => _owner != null && Feature != null;
    public bool CanExpand => Editor != null;
    public bool IsExpanded
    {
        get;
        set => SetProperty(ref field, value);
    }
    public bool IsFeatureEnabled => Feature?.BaseValues.IsEnabled ?? true;
    internal bool IsFeatureActive => Feature?.IsEnabled ?? true;
    public double EditorOpacity => IsFeatureEnabled ? 1.0 : 0.5;
    public Windows.UI.Text.TextDecorations HeaderDecorations => IsFeatureEnabled
        ? Windows.UI.Text.TextDecorations.None
        : Windows.UI.Text.TextDecorations.Strikethrough;
    public Icon ToggleEnabledIcon => IsFeatureEnabled ? Icon.Eye : Icon.EyeOff;
    public string ToggleEnabledToolTip => IsFeatureEnabled ? "禁用特性" : "启用特性";
    public IRelayCommand RemoveCommand
    {
        get;
    }
    public IRelayCommand ToggleEnabledCommand
    {
        get;
    }

    internal void Rebind(object model, object settings, FeatureInfo? feature)
    {
        var wasEnabled = IsFeatureEnabled;
        if (Feature != null) Feature.BaseValues.PropertyChanged -= OnFeaturePropertyChanged;
        Model = model;
        Settings = settings;
        Feature = feature;
        _owner = feature == null ? null : (IFeatureContainer)model;
        if (feature != null) feature.BaseValues.PropertyChanged += OnFeaturePropertyChanged;

        OnPropertyChanged(nameof(Model));
        OnPropertyChanged(nameof(Settings));
        OnPropertyChanged(nameof(Feature));
        if (wasEnabled != IsFeatureEnabled) RefreshEnabledState();
    }

    internal void DetachEditor() => Editor = null;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (Feature != null)
        {
            Feature.BaseValues.PropertyChanged -= OnFeaturePropertyChanged;
        }
    }

    private void ToggleEnabled()
    {
        if (Feature != null)
        {
            Feature.BaseValues.IsEnabled = !IsFeatureEnabled;
        }
    }

    private void OnFeaturePropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (string.IsNullOrEmpty(args.PropertyName) || args.PropertyName == nameof(FeatureInfo.IsEnabled))
        {
            RefreshEnabledState();
        }
    }

    private void RefreshEnabledState()
    {
        IsExpanded = IsFeatureEnabled;
        OnPropertyChanged(nameof(IsFeatureEnabled));
        OnPropertyChanged(nameof(EditorOpacity));
        OnPropertyChanged(nameof(HeaderDecorations));
        OnPropertyChanged(nameof(ToggleEnabledIcon));
        OnPropertyChanged(nameof(ToggleEnabledToolTip));
    }

    private void RemoveFeature()
    {
        if (_owner != null && Feature != null)
        {
            _owner.Features.Remove(Feature);
        }
    }
}
