using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Services.WebView;
using OhMyLockScreen.Shared;
using OhMyLockScreen.Shared.Models.WallpaperEngine;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Media.Imaging;

namespace OhMyLockScreen.Controls.SceneManager;

public sealed partial class WallpaperEngineImportItemViewModel(WallpaperEngineLibraryItem item, Action selectionChanged)
    : ObservableObject
{
    public WallpaperEngineLibraryItem Item { get; } = item;
    public string KindLabel => Item.Kind == WallpaperEngineContentKind.Video ? "视频" : "网页";
    public string Author => string.IsNullOrWhiteSpace(Item.Author) ? "未知作者" : Item.Author;

    public BitmapImage? Preview
    {
        get
        {
            if (Item.PreviewPath == null)
            {
                return null;
            }

            var path = Path.GetRelativePath(ApplicationData.Current.LocalFolder.Path, Item.PreviewPath).Replace('\\', '/');
            return new BitmapImage
            {
                DecodePixelWidth = 360,
                UriSource = new Uri($"ms-appdata:///local/{path}")
            };
        }
    }

    [ObservableProperty]
    private bool _isSelected;

    partial void OnIsSelectedChanged(bool value) => selectionChanged();
}

public sealed class WallpaperEnginePreviewButton : ToggleButton
{
    public WallpaperEnginePreviewButton()
    {
        RegisterPropertyChangedCallback(IsPointerOverProperty, OnInteractionChanged);
        RegisterPropertyChangedCallback(IsPressedProperty, OnInteractionChanged);
    }

    private void OnInteractionChanged(DependencyObject sender, DependencyProperty property)
    {
        if (Content is PreviewCardSurface surface && (property == IsPointerOverProperty || IsPointerOver))
        {
            surface.SetInteraction(IsPointerOver, IsPressed, useTransitions: true);
        }
    }
}

public sealed class WallpaperEngineImportRequestedEventArgs(
    IReadOnlyList<WallpaperEngineLibraryItem> items,
    bool addDefaultComponents) : EventArgs
{
    public IReadOnlyList<WallpaperEngineLibraryItem> Items { get; } = items;
    public bool AddDefaultComponents { get; } = addDefaultComponents;
}

public sealed partial class WallpaperEngineImportDrawer : UserControl
{
    private readonly IWallpaperEngineLibraryService _library = IAppHost.GetRequiredService<IWallpaperEngineLibraryService>();
    private CancellationTokenSource? _scan;
    private WallpaperEngineLibraryResult? _result;
    private WallpaperEngineImportItemViewModel[] _items = [];
    private string? _additionalDirectory;

    public event EventHandler<WallpaperEngineImportRequestedEventArgs>? ImportRequested;
    public event EventHandler? CloseRequested;

    public WallpaperEngineImportDrawer()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs args) => await ScanAsync();

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        _scan?.Cancel();
        ReleaseResults();
    }

    private void ReleaseResults()
    {
        Cards.ItemsSource = null;
        _items = [];
        if (_result is { } result)
        {
            _result = null;
            _ = Task.Run(result.Dispose);
        }
    }

    private async Task ScanAsync()
    {
        _scan?.Cancel();
        using var scan = new CancellationTokenSource();
        _scan = scan;
        var dispatcher = Dispatcher;
        ReleaseResults();
        ImportButton.IsEnabled = false;
        ImportButton.Content = "导入";
        ErrorPanel.Visibility = EmptyPanel.Visibility = Visibility.Collapsed;
        Cards.ItemTemplate = (DataTemplate)Resources["SkeletonTemplate"];
        Cards.ItemsSource = Enumerable.Range(0, 12).ToArray();
        WallpaperEngineLibraryResult? result = null;
        try
        {
            result = await _library.ScanAsync(_additionalDirectory, scan.Token).ConfigureAwait(false);
            await dispatcher.TryRunAsync(CoreDispatcherPriority.Normal, () =>
            {
                if (scan.IsCancellationRequested || !IsLoaded)
                {
                    return;
                }

                _result = result;
                result = null;
                _items = _result.Items.Select(item => new WallpaperEngineImportItemViewModel(item, UpdateSelection)).ToArray();
                Cards.ItemsSource = null;
                Cards.ItemTemplate = (DataTemplate)Resources["WallpaperTemplate"];
                ApplyFilter();
            });
        }
        catch (OperationCanceledException) when (scan.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            if (!scan.IsCancellationRequested)
            {
                await dispatcher.TryRunAsync(CoreDispatcherPriority.Normal, () =>
                {
                    if (!scan.IsCancellationRequested && IsLoaded)
                    {
                        ReleaseResults();
                        ErrorText.Text = error.Message;
                        ErrorPanel.Visibility = Visibility.Visible;
                    }
                });
            }
        }
        finally
        {
            result?.Dispose();
            Interlocked.CompareExchange(ref _scan, null, scan);
        }
    }

    private void ApplyFilter()
    {
        if (_result == null)
        {
            return;
        }

        var query = FilterText.Text.Trim();
        var filtered = _items.Where(model =>
        {
            var item = model.Item;
            var enabled = item.Kind == WallpaperEngineContentKind.Video ? VideoFilter : WebFilter;
            return enabled.IsChecked == true && (item.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                || item.Description.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                || item.Author.Contains(query, StringComparison.CurrentCultureIgnoreCase));
        }).ToArray();
        Cards.ItemsSource = filtered;
        EmptyText.Text = _items.Length == 0 ? "没有找到可导入的壁纸" : "没有匹配的壁纸";
        EmptyPanel.Visibility = filtered.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateSelection();
    }

    private void UpdateSelection()
    {
        var count = _items.Count(item => item.IsSelected);
        ImportButton.IsEnabled = count > 0;
        ImportButton.Content = count == 0 ? "导入" : $"导入 ({count})";
    }

    private void OnFilterTextChanged(object sender, TextChangedEventArgs args) => ApplyFilter();

    private void OnFilterClick(object sender, RoutedEventArgs args) => ApplyFilter();

    private async void OnChooseFolderClick(object sender, RoutedEventArgs args)
    {
        var dispatcher = Dispatcher;
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        var folder = await picker.PickSingleFolderAsync();
        if (folder == null)
        {
            return;
        }

        await dispatcher.TryRunAsync(CoreDispatcherPriority.Normal, () =>
        {
            if (IsLoaded)
            {
                _additionalDirectory = folder.Path;
                _ = ScanAsync();
            }
        });
    }

    private async void OnRetryClick(object sender, RoutedEventArgs args) => await ScanAsync();

    private void OnImportClick(object sender, RoutedEventArgs args)
    {
        var selected = _items.Where(item => item.IsSelected).Select(item => item.Item).ToArray();
        if (selected.Length > 0)
        {
            ImportButton.IsEnabled = false;
            ImportRequested?.Invoke(this, new WallpaperEngineImportRequestedEventArgs(
                selected, DefaultComponentsCheckBox.IsChecked == true));
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs args) => CloseRequested?.Invoke(this, EventArgs.Empty);
}
