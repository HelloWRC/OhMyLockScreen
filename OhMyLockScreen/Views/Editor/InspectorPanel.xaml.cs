using System.Collections.ObjectModel;
using FluentIcons.Common;
using OhMyLockScreen.Core;
using OhMyLockScreen.Shared.Abstractions.Controls;
using OhMyLockScreen.Shared.Abstractions.Models.FeatureHost;
using OhMyLockScreen.Shared.Abstractions.Services.FeatureHost;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using OhMyLockScreen.Shared.Attributes;
using OhMyLockScreen.Shared.Controls.Scene;
using OhMyLockScreen.Shared.Models.FeatureHost;
using OhMyLockScreen.Shared.Models.Scene;
using OhMyLockScreen.Shared.Services.FeatureHost;
using OhMyLockScreen.ViewModels;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace OhMyLockScreen.Views.Editor;

[EditorPanelInfo("omls.inspector", "属性", Icon.Options, EditorDockGroup.RightTop, true)]
public sealed partial class InspectorPanel : EditorPanelPageBase
{
    private readonly IComponentsService _components = IAppHost.GetRequiredService<IComponentsService>();
    private readonly IFeatureService _features = IAppHost.GetRequiredService<IFeatureService>();
    private readonly FeatureRegistryService _featureRegistry = IAppHost.GetRequiredService<FeatureRegistryService>();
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
        try
        {
            if (model is ComponentSettings component)
            {
                var info = ViewModel.Library.FirstOrDefault(entry => entry.Id == component.Id);
                var title = info == null || component.HasMissingSettings ? $"缺少插件 · {component.Id}" : info.Name;
                var existing = FindSection(component, title, component.Settings);
                if (existing == null)
                {
                    var editor = _components.CreateSettingsControl(component);
                    existing = new InspectorSection(title, editor, component, component.Settings);
                }

                desired.Add(existing);
            }
            else if (model is LayerSettings layer)
            {
                desired.Add(FindSection(layer, "图层布局", layer) ?? new InspectorSection("图层布局", null, layer, layer));
            }

            if (model is IFeatureContainer container)
            {
                foreach (var feature in container.Features.ToArray())
                {
                    var metadata = _featureRegistry.Find(feature.Id);
                    var title = metadata == null || feature.HasMissingSettings ? $"缺少插件 · {feature.Id}" : metadata.Name;
                    var existing = FindSection(model, title, feature.Settings, feature);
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

            foreach (var removed in Sections.Where(section => !desired.Contains(section)).ToArray())
            {
                ReleaseSection(removed);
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

    private InspectorSection? FindSection(object model, string title, object? settings, FeatureInfo? feature = null) =>
        Sections.FirstOrDefault(section =>
            ReferenceEquals(section.Model, model) && ReferenceEquals(section.Feature, feature)
            && ReferenceEquals(section.Settings, settings) && section.Title == title);

    private static void ReleaseSection(InspectorSection section)
    {
        if (section.Editor is FeatureSettingsControlBase featureEditor)
        {
            featureEditor.TargetElement = null;
        }

        if (section.Editor is ISceneBlobContextTarget blobTarget)
        {
            blobTarget.BlobUriConverter = null;
        }

        section.Dispose();
    }

    private void ClearSections()
    {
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
