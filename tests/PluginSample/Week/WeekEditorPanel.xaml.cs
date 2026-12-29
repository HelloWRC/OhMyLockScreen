using FluentIcons.Common;
using Microsoft.Extensions.Logging;
using OhMyLockScreen.Shared.Abstractions.Controls;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Attributes;
using OhMyLockScreen.Shared.Models.Scene;
using Windows.UI.Xaml;

namespace Week;

[EditorPanelInfo("dev.example.week.editor", "组件名称", Icon.Calendar, EditorDockGroup.BottomLeft, true)]
public sealed partial class WeekEditorPanel : EditorPanelPageBase, IDisposable
{
    private static int _created;
    private static int _disposed;
    private readonly int _instance = Interlocked.Increment(ref _created);
    private readonly ILogger<WeekEditorPanel> _logger;

    public WeekEditorPanel(ILogger<WeekEditorPanel> logger)
    {
        _logger = logger;
        InitializeComponent();
        _logger.LogInformation("已创建组件名称面板 #{Instance}", _instance);
    }

    private bool IsComponent(INode? node) => node is ComponentSettings;

    private string FormatHeader(string? name) => string.IsNullOrWhiteSpace(name) ? "组件名称" : name;

    private void OnSelectScene(object sender, RoutedEventArgs args) => Context.Select(Context.Scene);

    private void OnAddLayer(object sender, RoutedEventArgs args) => Context.AddLayer();

    public void Dispose()
    {
        Bindings.StopTracking();
        _logger.LogInformation("已释放组件名称面板 #{Instance}，累计释放 {Count} 个",
            _instance, Interlocked.Increment(ref _disposed));
    }
}
