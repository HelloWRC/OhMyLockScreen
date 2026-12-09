using System.Collections.ObjectModel;
using OhMyLockScreen.Models.Scene;
using OhMyLockScreen.Services.WebView;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using TreeView = Microsoft.UI.Xaml.Controls.TreeView;
using TreeViewItem = Microsoft.UI.Xaml.Controls.TreeViewItem;
using TreeViewItemInvokedEventArgs = Microsoft.UI.Xaml.Controls.TreeViewItemInvokedEventArgs;

namespace OhMyLockScreen.Controls.Components;

public sealed partial class WebPackageFilePickerDrawer : UserControl
{
    private readonly ObservableCollection<WebPackageTreeNode> _rootNodes = [];
    private Action<string>? _onEntrySelected;
    private WebPackageTreeNode? _selectedFileNode;

    public event EventHandler? CloseRequested;

    public WebPackageFilePickerDrawer()
    {
        InitializeComponent();
        PackageTree.ItemsSource = _rootNodes;
    }

    internal void Configure(
        string? packageFileName,
        WebPackageInspectionResult inspection,
        string? currentEntryFile,
        Action<string> onEntrySelected)
    {
        ArgumentNullException.ThrowIfNull(inspection);
        ArgumentNullException.ThrowIfNull(onEntrySelected);

        _onEntrySelected = onEntrySelected;
        _selectedFileNode = null;
        _rootNodes.Clear();

        PackageTitleText.Text = string.IsNullOrWhiteSpace(packageFileName)
            ? "本地网页资源包"
            : packageFileName;
        ToolTipService.SetToolTip(PackageTitleText, PackageTitleText.Text);

        if (inspection.WallpaperEngineProject is { } wp)
        {
            WallpaperEngineEntryHint.Text = $"检测到 Wallpaper Engine 入口：{wp.EntryFile}";
            WallpaperEngineBanner.Visibility = Visibility.Visible;
        }
        else
        {
            WallpaperEngineBanner.Visibility = Visibility.Collapsed;
        }

        // 克隆树节点，避免抽屉的展开状态污染缓存中的只读元数据。
        foreach (var root in inspection.RootNodes)
        {
            _rootNodes.Add(CloneNode(root));
        }

        EmptyState.Visibility = _rootNodes.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        var normalizedCurrent = WebView2ComponentSettings.NormalizeEntryPath(currentEntryFile);
        if (normalizedCurrent != null && TryFindAndExpand(_rootNodes, normalizedCurrent, out var match))
        {
            SetSelectedFile(match);
            PackageTree.SelectedItem = match;
        }
        else
        {
            if (_rootNodes.Count == 1 && _rootNodes[0].IsDirectory)
            {
                _rootNodes[0].IsExpanded = true;
            }

            SetSelectedFile(null);
            PackageTree.SelectedItem = null;
        }
    }

    private void OnTreeItemInvoked(TreeView sender, TreeViewItemInvokedEventArgs args)
    {
        if (args.InvokedItem is not WebPackageTreeNode node)
        {
            return;
        }

        if (node.IsDirectory)
        {
            node.IsExpanded = !node.IsExpanded;
            return;
        }

        SetSelectedFile(node);
    }

    private void OnTreeItemDoubleTapped(object sender, DoubleTappedRoutedEventArgs args)
    {
        if (sender is TreeViewItem container
            && PackageTree.ItemFromContainer(container) is WebPackageTreeNode { IsDirectory: false } node)
        {
            args.Handled = true;
            SetSelectedFile(node);
            CommitSelection();
        }
    }

    private void OnConfirmClick(object sender, RoutedEventArgs args) => CommitSelection();

    private void OnCancelClick(object sender, RoutedEventArgs args) => CloseRequested?.Invoke(this, EventArgs.Empty);

    private void CommitSelection()
    {
        if (_selectedFileNode is not { IsDirectory: false } selected)
        {
            return;
        }

        _onEntrySelected?.Invoke(selected.RelativePath);
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private void SetSelectedFile(WebPackageTreeNode? node)
    {
        _selectedFileNode = node is { IsDirectory: false } ? node : null;
        ConfirmButton.IsEnabled = _selectedFileNode != null;
        if (_selectedFileNode != null)
        {
            SelectedPathTextBox.Text = _selectedFileNode.RelativePath;
            ToolTipService.SetToolTip(SelectedPathTextBox, _selectedFileNode.RelativePath);
        }
        else
        {
            SelectedPathTextBox.Text = string.Empty;
            ToolTipService.SetToolTip(SelectedPathTextBox, null);
        }
    }

    private static WebPackageTreeNode CloneNode(WebPackageTreeNode source)
    {
        var clone = new WebPackageTreeNode(source.Name, source.RelativePath, source.IsDirectory, source.IsHtmlFile);
        foreach (var child in source.Children)
        {
            clone.Children.Add(CloneNode(child));
        }

        return clone;
    }

    private static bool TryFindAndExpand(
        IEnumerable<WebPackageTreeNode> nodes,
        string targetRelativePath,
        out WebPackageTreeNode? found)
    {
        foreach (var node in nodes)
        {
            if (!node.IsDirectory
                && string.Equals(node.RelativePath, targetRelativePath, StringComparison.OrdinalIgnoreCase))
            {
                found = node;
                return true;
            }

            if (node.IsDirectory && TryFindAndExpand(node.Children, targetRelativePath, out found))
            {
                node.IsExpanded = true;
                return true;
            }
        }

        found = null;
        return false;
    }
}
