using System.Collections.Specialized;
using OhMyLockScreen.Helpers.UI;
using OhMyLockScreen.ViewModels;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;

namespace OhMyLockScreen.Controls.SceneManager;

/// <summary>多显示器可视化选择与配置方案管理面板。</summary>
public sealed partial class MonitorSelectorPanel : UserControl
{
    public static readonly DependencyProperty ViewModelProperty = DependencyProperty.Register(
        nameof(ViewModel),
        typeof(SceneManagerViewModel),
        typeof(MonitorSelectorPanel),
        new PropertyMetadata(null, OnViewModelChanged));

    private SceneManagerViewModel? _subscribedViewModel;

    public SceneManagerViewModel? ViewModel
    {
        get => (SceneManagerViewModel?)GetValue(ViewModelProperty);
        set => SetValue(ViewModelProperty, value);
    }

    public event EventHandler? CloseRequested;
    public event EventHandler? ChangeSceneRequested;
    public event EventHandler? RemoveSceneRequested;
    public event EventHandler? SaveProfileRequested;
    public event EventHandler<MonitorProfileListItem>? LoadProfileRequested;
    public event EventHandler<MonitorProfileListItem>? DeleteProfileRequested;

    public MonitorSelectorPanel()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public static Thickness ToMargin(double left, double top) => new(left, top, 0, 0);

    public static ImageSource? ToImageSource(Uri? uri) =>
        uri == null
            ? null
            : new BitmapImage(uri) { DecodePixelWidth = 640 };

    internal void UpdateTopologyLayout()
    {
        var vm = ViewModel;
        if (vm == null || vm.Monitors.Count == 0)
        {
            return;
        }

        var width = TopologySurface.ActualWidth;
        var height = TopologySurface.ActualHeight;
        if (width <= 0 || height <= 0)
        {
            return;
        }

        var monitors = vm.Monitors.Select(static tile => tile.Monitor).ToArray();
        var layouts = MonitorTopologyLayout.Calculate(monitors, width, height);
        for (var i = 0; i < layouts.Count && i < vm.Monitors.Count; i++)
        {
            var tile = vm.Monitors[i];
            var layout = layouts[i];
            tile.CanvasLeft = layout.Left;
            tile.CanvasTop = layout.Top;
            tile.TileWidth = layout.Width;
            tile.TileHeight = layout.Height;
        }
    }

    private static void OnViewModelChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var panel = (MonitorSelectorPanel)sender;
        panel.AttachViewModel(args.NewValue as SceneManagerViewModel);
        panel.Bindings.Update();
        panel.UpdateTopologyLayout();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        AttachViewModel(ViewModel);
        UpdateTopologyLayout();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (IsLoaded)
        {
            return;
        }

        DetachViewModel();
    }

    private void AttachViewModel(SceneManagerViewModel? viewModel)
    {
        if (ReferenceEquals(_subscribedViewModel, viewModel))
        {
            return;
        }

        DetachViewModel();
        _subscribedViewModel = viewModel;
        if (viewModel != null)
        {
            viewModel.Monitors.CollectionChanged += OnMonitorsCollectionChanged;
        }
    }

    private void DetachViewModel()
    {
        if (_subscribedViewModel != null)
        {
            _subscribedViewModel.Monitors.CollectionChanged -= OnMonitorsCollectionChanged;
            _subscribedViewModel = null;
        }
    }

    private void OnMonitorsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        UpdateTopologyLayout();

    private void OnTopologySurfaceSizeChanged(object sender, SizeChangedEventArgs e) =>
        UpdateTopologyLayout();

    private void OnMonitorTileClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: MonitorTileItem tile })
        {
            ViewModel?.SelectMonitor(tile);
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) =>
        CloseRequested?.Invoke(this, EventArgs.Empty);

    private void OnChangeSceneClick(object sender, RoutedEventArgs e) =>
        ChangeSceneRequested?.Invoke(this, EventArgs.Empty);

    private void OnRemoveSceneClick(object sender, RoutedEventArgs e) =>
        RemoveSceneRequested?.Invoke(this, EventArgs.Empty);

    private void OnSaveProfileClick(object sender, RoutedEventArgs e) =>
        SaveProfileRequested?.Invoke(this, EventArgs.Empty);

    private void OnProfileItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is MonitorProfileListItem profile)
        {
            ProfilesFlyout.Hide();
            LoadProfileRequested?.Invoke(this, profile);
        }
    }

    private void OnDeleteProfileClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: MonitorProfileListItem profile })
        {
            DeleteProfileRequested?.Invoke(this, profile);
        }
    }
}
