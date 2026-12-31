using System.Collections.ObjectModel;
using FluentIcons.Common;
using OhMyLockScreen.Core;
using OhMyLockScreen.Shared.Abstractions.Controls;
using OhMyLockScreen.Shared.Abstractions.Models.FeatureHost;
using OhMyLockScreen.Shared.Abstractions.Services.FeatureHost;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using OhMyLockScreen.Shared.Attributes;
using OhMyLockScreen.Shared.Controls.Editing;
using OhMyLockScreen.Shared.Controls.Scene;
using OhMyLockScreen.Shared.Models.FeatureHost;
using OhMyLockScreen.Shared.Models.Scene;
using OhMyLockScreen.Shared.Services.FeatureHost;
using OhMyLockScreen.ViewModels;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;

namespace OhMyLockScreen.Views.Editor;

[EditorPanelInfo("omls.inspector", "属性", Icon.Options, EditorDockGroup.RightTop, true)]
public sealed partial class InspectorPanel : EditorPanelPageBase
{
    private readonly IComponentsService _components = IAppHost.GetRequiredService<IComponentsService>();
    private readonly IFeatureService _features = IAppHost.GetRequiredService<IFeatureService>();
    private readonly FeatureRegistryService _featureRegistry = IAppHost.GetRequiredService<FeatureRegistryService>();
    // 只暂存上一次切走时多出的控件，不按场景节点缓存。
    private readonly Dictionary<(bool Feature, string Id, Type Settings), UserControl> _spareEditors = [];
    private SceneEditorPage _host = null!;
    private IFeatureContainer? _featureTarget;
    private bool _updatingInspector;
    private bool _refreshPending;
    private bool _disposed;

    private SceneEditorViewModel ViewModel => _host.ViewModel;
    internal ObservableCollection<InspectorSection> Sections { get; } = [];

    public InspectorPanel()
    {
        InitializeComponent();
        Unloaded += OnUnloaded;
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        if (!_disposed && !IsLoaded)
        {
            _host.RefreshFeatureEditorTargets();
        }
    }

    internal void Attach(SceneEditorPage host)
    {
        _host = host;
        RefreshInspector();
    }

    private string FormatHeader(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return "属性";
        }

        if (ViewModel.SelectedModel is ComponentSettings component && string.IsNullOrWhiteSpace(component.BaseValues.Name)
            && title.StartsWith('[') && title.EndsWith(']'))
        {
            title = title[1..^1];
        }

        return $"属性: {title}";
    }

    internal void RefreshInspector()
    {
        if (_disposed)
        {
            return;
        }

        if (_updatingInspector)
        {
            _refreshPending = true;
            return;
        }

        _updatingInspector = true;
        try
        {
            do
            {
                _refreshPending = false;
                RefreshSections();
            }
            while (_refreshPending && !_disposed);
        }
        catch (Exception exception)
        {
            ClearSections();
            _host.ShowError(exception);
        }
        finally
        {
            _updatingInspector = false;
            _host.RefreshFeatureEditorTargets();
        }
    }

    private void RefreshSections()
    {
        var model = ViewModel.SelectedModel;
        List<InspectorSection> desired = [];
        var switching = Sections.Count > 0 && !ReferenceEquals(Sections[0].Model, model);
        var focused = switching ? GetFocusedSection() : null;
        try
        {
            if (model is ComponentSettings component)
            {
                var info = ViewModel.Library.FirstOrDefault(entry => entry.Id == component.Id);
                var title = info == null || component.HasMissingSettings ? $"缺少插件 · {component.Id}" : info.Name;
                var existing = FindSection(component, title, component.Settings, focused);
                if (existing == null)
                {
                    var editor = _components.CreateSettingsControl(component);
                    existing = new InspectorSection(title, editor, component, component.Settings);
                }

                desired.Add(existing);
            }
            else if (model is LayerSettings layer)
            {
                desired.Add(FindSection(layer, "图层布局", layer, focused) ?? new InspectorSection("图层布局", null, layer, layer));
            }

            if (model is IFeatureContainer container)
            {
                foreach (var feature in container.Features.ToArray())
                {
                    var metadata = _featureRegistry.Find(feature.Id);
                    var title = metadata == null || feature.HasMissingSettings ? $"缺少插件 · {feature.Id}" : metadata.Name;
                    var existing = FindSection(model, title, feature.Settings, focused, feature);
                    if (existing == null)
                    {
                        var editor = _features.CreateSettingsControl(feature);
                        existing = new InspectorSection(title, editor, model, feature.Settings, container, feature);
                    }

                    desired.Add(existing);
                }
            }

            if (_disposed || !ReferenceEquals(model, ViewModel.SelectedModel))
            {
                _refreshPending = true;
                return;
            }

            var removedSections = Sections.Where(section => !desired.Contains(section)).ToArray();
            if (removedSections.Length > 0) _spareEditors.Clear();
            foreach (var removed in removedSections)
            {
                ReleaseSection(removed);
                if (switching && removed != focused && removed.Editor is { } editor &&
                    removed.Settings is { } settings && CanReuse(editor, settings) &&
                    (removed.Feature?.Id ?? (removed.Model as ComponentSettings)?.Id) is { } id)
                {
                    removed.DetachEditor();
                    _spareEditors[(removed.Feature != null, id, settings.GetType())] = editor;
                }
                Sections.Remove(removed);
            }

            for (var index = 0; index < desired.Count; index++)
            {
                var current = Sections.IndexOf(desired[index]);
                if (current < 0)
                {
                    Sections.Insert(index, desired[index]);
                }
                else if (current != index)
                {
                    Sections.Move(current, index);
                }
            }
        }
        finally
        {
            // 插件构造设置控件时可能改变选择或抛出异常，未挂载的节也要解除订阅。
            foreach (var section in desired.Where(section => !Sections.Contains(section)))
            {
                ReleaseSection(section);
            }
        }
    }

    private InspectorSection? GetFocusedSection()
    {
        var current = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362) && XamlRoot != null
            ? FocusManager.GetFocusedElement(XamlRoot) as DependencyObject
            : FocusManager.GetFocusedElement() as DependencyObject;
        for (; current != null && current != this; current = VisualTreeHelper.GetParent(current))
        {
            if (current is FrameworkElement { DataContext: InspectorSection section }) return section;
            if (current is UserControl editor && Sections.FirstOrDefault(item => item.Editor == editor) is { } found)
                return found;
        }
        return null;
    }

    private InspectorSection? FindSection(object model, string title, object? settings, InspectorSection? focused,
        FeatureInfo? feature = null)
    {
        foreach (var section in Sections)
        {
            if (section.Title != title) continue;
            if (ReferenceEquals(section.Model, model))
            {
                if (ReferenceEquals(section.Feature, feature) && ReferenceEquals(section.Settings, settings))
                    return section;
                continue;
            }

            // 保留正在编辑的旧控件直到卸载，避免失焦提交到新对象。
            if (section == focused || settings == null || section.Settings?.GetType() != settings.GetType())
                continue;
            if (feature != null ? section.Feature?.Id != feature.Id
                : section.Feature != null || !SameNodeKind(section.Model, model))
                continue;

            var editor = section.Editor;
            if (editor == null && model is not LayerSettings) continue;
            if (editor != null && !CanReuse(editor, settings)) continue;

            // 必须先断开旧画布目标，避免自动尺寸同步读取上一个组件的尺寸。
            ClearTargets(section);
            section.Rebind(model, settings, feature);
            if (editor != null) BindEditor(editor, settings);
            return section;
        }

        if (settings != null && (feature?.Id ?? (model as ComponentSettings)?.Id) is { } id &&
            _spareEditors.Remove((feature != null, id, settings.GetType()), out var spare) &&
            !spare.IsLoaded && VisualTreeHelper.GetParent(spare) == null)
        {
            BindEditor(spare, settings);
            return new InspectorSection(title, spare, model, settings, feature == null ? null : (IFeatureContainer)model, feature);
        }
        return null;
    }

    private static bool CanReuse(UserControl editor, object settings) =>
        editor is GeneratedFeatureSettingsControl or IReusableSettingsControl ||
        (settings.GetType().Assembly == typeof(InspectorPanel).Assembly &&
         editor.GetType().Assembly == typeof(InspectorPanel).Assembly);

    private static void BindEditor(UserControl editor, object settings)
    {
        if (editor is ControlWithSettingsBase control) control.SetSettings(settings);
        editor.DataContext = settings;
    }

    private static bool SameNodeKind(object previous, object current) => (previous, current) switch
    {
        (ComponentSettings a, ComponentSettings b) => a.Id == b.Id,
        (LayerSettings, LayerSettings) => true,
        _ => false
    };

    private static void ReleaseSection(InspectorSection section)
    {
        ClearTargets(section);
        section.Dispose();
    }

    private static void ClearTargets(InspectorSection section)
    {
        if (section.Editor is FeatureSettingsControlBase featureEditor)
        {
            featureEditor.TargetElement = null;
        }

        if (section.Editor is ISceneBlobContextTarget blobTarget)
        {
            blobTarget.BlobUriConverter = null;
        }
    }

    private void ClearSections()
    {
        _spareEditors.Clear();
        foreach (var section in Sections)
        {
            ReleaseSection(section);
        }

        Sections.Clear();
    }

    private void OnAddFeatureMenuOpening(object sender, object args)
    {
        if (_disposed || !Context.IsActive || sender is not MenuFlyout menu)
        {
            return;
        }

        _featureTarget = ViewModel.SelectedModel as IFeatureContainer;
        menu.Items.Clear();
        if (_featureTarget != null)
        {
            var target = _featureTarget switch
            {
                ComponentSettings => typeof(ComponentPresenter),
                LayerSettings => typeof(LayerPresenter),
                _ => typeof(ScenePresenter)
            };
            var template = (DataTemplate)Resources["AddFeatureMenuItemTemplate"];
            foreach (var info in _featureRegistry.Registered.Where(info =>
                info.CanAttach(target, _featureTarget) && _featureTarget.Features.All(feature => feature.Id != info.Id)))
            {
                var item = (MenuFlyoutItem)template.LoadContent();
                item.DataContext = info;
                menu.Items.Add(item);
            }
        }

        if (menu.Items.Count == 0)
        {
            menu.Items.Add((MenuFlyoutItem)Resources["NoAvailableFeaturesMenuItem"]);
        }
    }

    private void OnAddFeatureClick(object sender, RoutedEventArgs args)
    {
        if (_disposed || !Context.IsActive || sender is not FrameworkElement { DataContext: FeatureRegisterInfo info }
            || _featureTarget == null || !ReferenceEquals(_featureTarget, ViewModel.SelectedModel)
            || _featureTarget.Features.Any(feature => feature.Id == info.Id))
        {
            return;
        }

        try
        {
            var feature = new FeatureInfo { Id = info.Id };
            if (info.ClientSettingsType != null)
            {
                feature.GetSettingsOrCreate(info.ClientSettingsType);
            }

            _featureTarget.Features.Add(feature);
        }
        catch (Exception exception)
        {
            _host.ShowError(exception);
        }
    }

    internal void Detach()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Unloaded -= OnUnloaded;
        _featureTarget = null;
        Bindings.StopTracking();
        ClearSections();
        _host?.RefreshFeatureEditorTargets();
    }
}
