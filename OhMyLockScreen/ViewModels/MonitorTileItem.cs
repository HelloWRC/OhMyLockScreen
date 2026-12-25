using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Models.Display;

namespace OhMyLockScreen.ViewModels;

/// <summary>多显示器选择拓扑图中的单台显示器磁贴状态。</summary>
public sealed partial class MonitorTileItem : ObservableObject
{
    public MonitorTileItem(DisplayMonitorInfo monitor)
    {
        _monitor = monitor;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(DisplayIndex),
        nameof(DisplayNumberText),
        nameof(IsPrimary),
        nameof(HeaderText),
        nameof(TooltipText),
        nameof(AutomationName))]
    private DisplayMonitorInfo _monitor;

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBoundScene), nameof(IsUnbound), nameof(TooltipText), nameof(AutomationName))]
    private Guid? _boundSceneId;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TooltipText), nameof(AutomationName))]
    private string _boundSceneName = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPreviewImage))]
    private Uri? _previewImageUri;

    [ObservableProperty]
    private double _canvasLeft;

    [ObservableProperty]
    private double _canvasTop;

    [ObservableProperty]
    private double _tileWidth = 200;

    [ObservableProperty]
    private double _tileHeight = 120;

    public int DisplayIndex => Monitor.DisplayIndex;
    public string DisplayNumberText => Monitor.DisplayIndex.ToString();
    public bool IsPrimary => Monitor.IsPrimary;
    public bool HasBoundScene => BoundSceneId is { } id && id != Guid.Empty;
    public bool IsUnbound => !HasBoundScene;
    public bool HasPreviewImage => PreviewImageUri != null;

    public string HeaderText => string.IsNullOrWhiteSpace(Monitor.FriendlyName)
        ? $"{Monitor.ResolutionText}, 显示器 {Monitor.DisplayIndex}"
        : $"{Monitor.ResolutionText}, {Monitor.FriendlyName}";

    public string TooltipText
    {
        get
        {
            var role = IsPrimary ? "（主显示器）" : string.Empty;
            var sceneLine = HasBoundScene
                ? $"当前场景：{BoundSceneName}"
                : "当前未配置场景";
            return $"显示器 {DisplayIndex}{role}\n{HeaderText}\n{sceneLine}";
        }
    }

    public string AutomationName => HasBoundScene
        ? $"显示器 {DisplayIndex}，{Monitor.DisplayTitle}，当前场景 {BoundSceneName}"
        : $"显示器 {DisplayIndex}，{Monitor.DisplayTitle}，未配置场景";
}
