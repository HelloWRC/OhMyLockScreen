using System.Collections.Specialized;
using FluentIcons.Common;
using OhMyLockScreen.Controls.Editor;
using OhMyLockScreen.Core;
using OhMyLockScreen.Shared.Abstractions.Controls;
using OhMyLockScreen.Shared.Attributes;
using OhMyLockScreen.Shared.Services.Scene;
using OhMyLockScreen.ViewModels;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace OhMyLockScreen.Views.Editor;

[EditorPanelInfo(PanelId, "错误列表", Icon.ErrorCircle, EditorDockGroup.BottomRight)]
public sealed partial class ErrorListPanel : EditorPanelPageBase
{
    internal const string PanelId = "omls.errors";
    private SceneEditorViewModel? _editor;
    private EditorDockHost? _dock;
    private DriverErrorList? _model;

    public ErrorListPanel() => InitializeComponent();

    internal void Attach(SceneEditorViewModel editor, EditorDockHost dock)
    {
        _editor = editor;
        _dock = dock;
    }

    internal void Detach()
    {
        StopObserving();
        _editor = null;
        _dock = null;
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        if (_editor == null || _model != null) return;
        _model = new DriverErrorList(_editor, IAppHost.GetRequiredService<ComponentRegistryService>());
        _model.Rows.CollectionChanged += OnRowsChanged;
        Errors.ItemsSource = _model.Rows;
        RefreshCount();
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        if (!IsLoaded) StopObserving();
    }

    private void StopObserving()
    {
        if (_model == null) return;
        Errors.ItemsSource = null;
        _model.Rows.CollectionChanged -= OnRowsChanged;
        _model.Dispose();
        _model = null;
    }

    private void OnRowsChanged(object? sender, NotifyCollectionChangedEventArgs args) => RefreshCount();

    private void RefreshCount()
    {
        var count = _model!.Rows.Count;
        Header = $"错误列表 ({count})";
        Empty.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs args)
    {
        var compact = args.NewSize.Width < 520;
        Headings.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        Errors.ItemTemplate = (DataTemplate)Resources[compact ? "CompactRow" : "TableRow"];
    }

    private void OnItemClick(object sender, ItemClickEventArgs args)
    {
        if (args.ClickedItem is DriverErrorRow row && _model?.Rows.Contains(row) == true && Context.Select(row.Node))
        {
            for (var parent = _editor?.SelectedItem?.Parent; parent != null; parent = parent.Parent)
            {
                parent.IsExpanded = true;
            }
            _dock?.EditDriver(row.Owner, row.Property, row.Label, row.Error);
        }
    }
}
