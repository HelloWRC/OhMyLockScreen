using System.ComponentModel;
using OhMyLockScreen.Models.Scene;
using OhMyLockScreen.Services.WebView;
using OhMyLockScreen.Core;
using OhMyLockScreen.Shared.Controls.UI;
using OhMyLockScreen.ViewModels;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using ColorPicker = Microsoft.UI.Xaml.Controls.ColorPicker;
using ColorChangedEventArgs = Microsoft.UI.Xaml.Controls.ColorChangedEventArgs;

namespace OhMyLockScreen.Controls.Components;

internal interface IWebPackageDrawerHost
{
    void OpenWebPackageFilePickerDrawer(
        string? packageFileName,
        WebPackageInspectionResult inspection,
        string? currentEntryFile,
        Action<string> onEntrySelected);
}

public sealed partial class WebView2SettingsControl : WebView2SettingsControlBase
{
    private static readonly IReadOnlyList<string> ZipFileTypes = [".zip"];

    private readonly WebPackageCacheService _webPackageCache;
    private WebView2ComponentSettings? _observedSettings;
    private WebPackageInspectionResult? _currentInspection;
    private bool _loaded;
    private bool _syncingUi;
    private bool _syncingColorPicker;

    public WallpaperEngineSettingsViewModel WallpaperEngine { get; } = new();

    public WebView2SettingsControl()
    {
        _webPackageCache = IAppHost.GetRequiredService<WebPackageCacheService>();
        InitializeComponent();
        PackagePicker.FileTypes = ZipFileTypes;
        PackagePicker.ValidateAsync = ValidateImportedPackageAsync;
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        _loaded = true;
        ObserveSettings(SettingsInternal as WebView2ComponentSettings);
        SyncFromSettings();
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        _loaded = false;
        PackagePicker.InvalidateSelection();
        ObserveSettings(null);
        WallpaperEngine.Clear();
    }

    protected override void OnSettingsChanged()
    {
        if (_loaded)
        {
            ObserveSettings(SettingsInternal as WebView2ComponentSettings);
        }

        SyncFromSettings();
    }

    protected override void OnBlobUriConverterChanged()
    {
        Bindings.Update();
        WallpaperEngine.UpdateBlobUriConverter(BlobUriConverter);
        RefreshLocalPackageState();
    }

    private void ObserveSettings(WebView2ComponentSettings? settings)
    {
        if (_observedSettings != null)
        {
            _observedSettings.BaseValues.PropertyChanged -= OnObservedSettingsPropertyChanged;
        }

        _observedSettings = settings;
        if (settings != null)
        {
            settings.BaseValues.PropertyChanged += OnObservedSettingsPropertyChanged;
        }
    }

    private void OnObservedSettingsPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (_syncingUi)
        {
            return;
        }

        if (args.PropertyName is nameof(WebView2ComponentSettings.WallpaperEngineLifecycleMode)
            or nameof(WebView2ComponentSettings.WallpaperEngineFpsLimit)
            or nameof(WebView2ComponentSettings.WallpaperEngineLanguage)
            or nameof(WebView2ComponentSettings.WallpaperEngineProperties)
            or nameof(WebView2ComponentSettings.WallpaperEngineFileProperties))
        {
            WallpaperEngine.SyncFromSettings();
            return;
        }

        SyncFromSettings();
    }

    private void SyncFromSettings()
    {
        if (SettingsInternal is not WebView2ComponentSettings model)
        {
            return;
        }

        var settings = model.BaseValues;
        _syncingUi = true;
        try
        {
            var modeIndex = settings.SourceMode == WebView2SourceMode.LocalPackage ? 1 : 0;
            if (SourceModeSelector.SelectedIndex != modeIndex)
            {
                SourceModeSelector.SelectedIndex = modeIndex;
            }

            var isLocal = settings.SourceMode == WebView2SourceMode.LocalPackage;
            WebsitePanel.Visibility = isLocal ? Visibility.Collapsed : Visibility.Visible;
            LocalPackagePanel.Visibility = isLocal ? Visibility.Visible : Visibility.Collapsed;

            if (!string.Equals(AddressTextBox.Text, settings.Uri, StringComparison.Ordinal))
            {
                AddressTextBox.Text = settings.Uri ?? string.Empty;
            }

            UpdateAddressValidation();
            AllowInteractionCheckBox.IsChecked = settings.AllowInteraction;

            if (!string.Equals(PackagePicker.BlobId, settings.PackageBlobId, StringComparison.OrdinalIgnoreCase))
            {
                PackagePicker.BlobId = settings.PackageBlobId;
            }
        }
        finally
        {
            _syncingUi = false;
        }

        RefreshLocalPackageState();
    }

    private void RefreshLocalPackageState()
    {
        if (SettingsInternal is not WebView2ComponentSettings model)
        {
            return;
        }

        var settings = model.BaseValues;
        _currentInspection = null;
        WallpaperEngineHintPanel.Visibility = Visibility.Collapsed;
        LocalPackageErrorText.Visibility = Visibility.Collapsed;
        LocalPackageErrorText.Text = string.Empty;

        if (settings.SourceMode != WebView2SourceMode.LocalPackage)
        {
            WallpaperEngine.Clear();
        }

        if (string.IsNullOrWhiteSpace(settings.PackageBlobId))
        {
            PackageStatusText.Text = "尚未选择网页资源包";
            ToolTipService.SetToolTip(PackageStatusText, null);
            EntryFilePanel.Visibility = Visibility.Collapsed;
            WallpaperEngine.Clear();
            return;
        }

        var displayName = string.IsNullOrWhiteSpace(settings.PackageFileName)
            ? $"资源包（{settings.PackageBlobId[..Math.Min(8, settings.PackageBlobId.Length)]}）"
            : settings.PackageFileName;
        PackageStatusText.Text = displayName;
        ToolTipService.SetToolTip(PackageStatusText, displayName);
        EntryFilePanel.Visibility = Visibility.Visible;

        var entryDisplay = string.IsNullOrWhiteSpace(settings.EntryFile) ? "尚未选择入口文件" : settings.EntryFile;
        EntryFileText.Text = entryDisplay;
        ToolTipService.SetToolTip(EntryFileText, string.IsNullOrWhiteSpace(settings.EntryFile) ? null : settings.EntryFile);

        var zipPath = BlobUriConverter?.ResolveFilePath(settings.PackageBlobId);
        if (string.IsNullOrWhiteSpace(zipPath))
        {
            SelectEntryFileButton.IsEnabled = false;
            WallpaperEngine.Clear();
            if (BlobUriConverter != null)
            {
                ShowLocalError("当前场景中找不到所选的网页资源包，请重新导入。");
            }

            return;
        }

        try
        {
            var inspection = _webPackageCache.GetOrInspect(zipPath, settings.PackageBlobId);
            _currentInspection = inspection;
            SelectEntryFileButton.IsEnabled = inspection.Files.Count > 0;

            if (inspection.WallpaperEngineProject is { } wp)
            {
                WallpaperEngineHintText.Text = string.IsNullOrWhiteSpace(wp.Title)
                    ? "已检测到 Wallpaper Engine 网页壁纸"
                    : $"Wallpaper Engine 壁纸：{wp.Title}";
                WallpaperEngineHintPanel.Visibility = Visibility.Visible;
                if (settings.SourceMode == WebView2SourceMode.LocalPackage)
                {
                    WallpaperEngine.Configure(model, wp, BlobUriConverter);
                }
                else
                {
                    WallpaperEngine.Clear();
                }
            }
            else
            {
                WallpaperEngine.Clear();
            }

            if (string.IsNullOrWhiteSpace(settings.EntryFile))
            {
                ShowLocalError("资源包中未找到默认 index.html，请点击下方按钮选择入口文件。");
            }
            else if (!inspection.HasEntry(settings.EntryFile))
            {
                ShowLocalError($"资源包中不存在入口文件：{settings.EntryFile}");
            }
        }
        catch (Exception exception)
        {
            SelectEntryFileButton.IsEnabled = false;
            WallpaperEngine.Clear();
            ShowLocalError(exception.Message);
        }
    }

    private async Task ValidateImportedPackageAsync(Uri blobUri)
    {
        var blobId = blobUri.Segments.Length > 0 ? blobUri.Segments[^1].Trim('/') : null;
        var zipPath = BlobUriConverter?.ResolveFilePath(blobId)
            ?? throw new FileNotFoundException("导入的网页资源包不存在。");

        var inspection = await Task.Run(() => WebPackageArchiveInspector.InspectFile(zipPath));
        if (inspection.Files.Count == 0)
        {
            throw new InvalidDataException("所选 ZIP 资源包中不包含可用文件。");
        }
    }

    private void OnSourceModeSelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_syncingUi || SettingsInternal is not WebView2ComponentSettings { BaseValues: var settings })
        {
            return;
        }

        var nextMode = SourceModeSelector.SelectedIndex == 1
            ? WebView2SourceMode.LocalPackage
            : WebView2SourceMode.Website;

        if (settings.SourceMode != nextMode)
        {
            settings.SourceMode = nextMode;
        }

        SyncFromSettings();
    }

    private void OnAddressTextChanged(object sender, TextChangedEventArgs args) => UpdateAddressValidation();

    private void OnAddressLostFocus(object sender, RoutedEventArgs args)
    {
        if (!_syncingUi && SettingsInternal is WebView2ComponentSettings { BaseValues: var settings })
        {
            settings.Uri = AddressTextBox.Text;
        }
    }

    private void OnAllowInteractionToggled(object sender, RoutedEventArgs args)
    {
        if (!_syncingUi && SettingsInternal is WebView2ComponentSettings { BaseValues: var settings })
        {
            settings.AllowInteraction = AllowInteractionCheckBox.IsChecked == true;
        }
    }

    private void OnPackageBlobPicked(object? sender, string fileName)
    {
        if (SettingsInternal is not WebView2ComponentSettings model)
        {
            return;
        }

        var settings = model.BaseValues;
        var blobId = PackagePicker.BlobId;
        if (string.IsNullOrWhiteSpace(blobId))
        {
            return;
        }

        string resolvedEntry = WebView2ComponentSettings.DefaultEntryFile;
        var zipPath = BlobUriConverter?.ResolveFilePath(blobId);
        if (!string.IsNullOrWhiteSpace(zipPath))
        {
            try
            {
                var inspection = _webPackageCache.GetOrInspect(zipPath, blobId);
                resolvedEntry = inspection.DefaultEntryFile ?? string.Empty;
            }
            catch (Exception exception)
            {
                ShowLocalError(exception.Message);
                return;
            }
        }

        var isDifferentPackage = !string.Equals(settings.PackageBlobId, blobId, StringComparison.OrdinalIgnoreCase);

        _syncingUi = true;
        try
        {
            settings.PackageBlobId = blobId;
            settings.PackageFileName = fileName;
            settings.EntryFile = resolvedEntry;
            if (isDifferentPackage)
            {
                model.ClearWallpaperEngineProperties();
            }
        }
        finally
        {
            _syncingUi = false;
        }

        RefreshLocalPackageState();
    }

    private void OnPackagePickFailed(object? sender, Exception error)
    {
        ShowLocalError(error.Message);
    }

    private void OnSelectEntryFileClick(object sender, RoutedEventArgs args)
    {
        if (SettingsInternal is not WebView2ComponentSettings { BaseValues: var settings } || _currentInspection is not { } inspection)
        {
            return;
        }

        for (DependencyObject? node = this; node != null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is not IWebPackageDrawerHost drawerHost)
            {
                continue;
            }

            drawerHost.OpenWebPackageFilePickerDrawer(
                settings.PackageFileName,
                inspection,
                settings.EntryFile,
                selectedEntry =>
                {
                    settings.EntryFile = selectedEntry;
                    RefreshLocalPackageState();
                });
            break;
        }
    }

    private void OnWallpaperColorFlyoutOpening(object sender, object args)
    {
        if (sender is Flyout { Target: FrameworkElement { DataContext: WallpaperEnginePropertyItem item }, Content: ColorPicker picker })
        {
            picker.Tag = item;
            _syncingColorPicker = true;
            try
            {
                picker.Color = item.ColorValue;
            }
            finally
            {
                _syncingColorPicker = false;
            }
        }
    }

    private void OnWallpaperColorPickerChanged(ColorPicker sender, ColorChangedEventArgs args)
    {
        if (!_syncingColorPicker && sender.Tag is WallpaperEnginePropertyItem item)
        {
            item.ColorValue = args.NewColor;
        }
    }

    private void OnWallpaperFilePickerLoaded(object sender, RoutedEventArgs args)
    {
        if (sender is BlobPicker { DataContext: WallpaperEnginePropertyItem item } picker)
        {
            picker.FileTypes = item.AcceptedFileTypes;
        }
    }

    private void OnWallpaperFilePicked(object? sender, string fileName)
    {
        if (sender is BlobPicker { DataContext: WallpaperEnginePropertyItem item, BlobId: { } blobId })
        {
            item.SetFile(blobId, fileName);
        }
    }

    private void OnWallpaperFilePickFailed(object? sender, Exception error)
    {
        if (sender is BlobPicker { DataContext: WallpaperEnginePropertyItem item })
        {
            item.FileErrorText = error.Message;
        }
    }

    private void UpdateAddressValidation()
    {
        AddressErrorText.Visibility = !string.IsNullOrWhiteSpace(AddressTextBox.Text)
            && WebView2ComponentSettings.ParseAddress(AddressTextBox.Text) == null
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void ShowLocalError(string message)
    {
        LocalPackageErrorText.Text = message;
        LocalPackageErrorText.Visibility = string.IsNullOrWhiteSpace(message)
            ? Visibility.Collapsed
            : Visibility.Visible;
    }
}
