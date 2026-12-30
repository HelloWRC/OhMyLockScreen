using System.ComponentModel;
using FluentIcons.Common;
using OhMyLockScreen.Core;
using OhMyLockScreen.Shared.Abstractions.Controls;
using OhMyLockScreen.Shared.Attributes;
using OhMyLockScreen.Shared.Services.FeatureHost;
using OhMyLockScreen.Shared.Services.Scene;
using OhMyLockScreen.ViewModels;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace OhMyLockScreen.Views.Editor;

[EditorPanelInfo("omls.managedProperties", "托管属性", Icon.Bug, EditorDockGroup.RightBottom)]
public sealed partial class ManagedPropertiesPanel : EditorPanelPageBase
{
    private readonly ManagedPropertiesViewModel _model = new(
        IAppHost.GetRequiredService<ComponentRegistryService>(),
        IAppHost.GetRequiredService<FeatureRegistryService>());

    internal IReadOnlyList<ManagedPropertyGroup> Groups => _model.Groups;

    public ManagedPropertiesPanel()
    {
        InitializeComponent();
        _model.PropertyChanged += OnModelChanged;
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        Context.PropertyChanged -= OnContextChanged;
        Context.PropertyChanged += OnContextChanged;
        UpdateSelection();
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        if (IsLoaded) return;
        Context.PropertyChanged -= OnContextChanged;
        _model.Select(null);
    }

    private void OnContextChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(Context.SelectedNode) or nameof(Context.IsActive))
        {
            UpdateSelection();
        }
    }

    private void UpdateSelection()
    {
        _model.Select(Context.IsActive ? Context.SelectedNode : null);
        Scroller.ChangeView(null, 0, null, true);
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(_model.Title))
        {
            Header = string.IsNullOrWhiteSpace(_model.Title) ? "托管属性" : $"托管属性 · {_model.Title}";
        }
        else if (args.PropertyName == nameof(_model.Groups))
        {
            ((Flyout)Resources["RegistrationFlyout"]).Hide();
            GroupList.ItemsSource = Groups;
            Table.Visibility = Groups.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            EmptyState.Visibility = Groups.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            EmptyState.Text = Context.SelectedNode == null ? "请选择场景、图层或组件" : "所选对象没有托管属性";
        }
    }

    private void OnDetailsOpening(object sender, object args)
    {
        if (sender is Flyout { Target: Button { DataContext: ManagedPropertyRow row }, Content: ContentControl details })
        {
            row.BeginEdit();
            details.Content = row;
        }
    }

    private void OnDetailsClosed(object sender, object args)
    {
        if (sender is Flyout { Content: ContentControl details }) details.Content = null;
    }
}
