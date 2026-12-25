using CommunityToolkit.Mvvm.ComponentModel;

namespace OhMyLockScreen.ViewModels;

public sealed partial class SceneCardItem(Guid id) : ObservableObject
{
    public Guid Id { get; } = id;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveAutomationName))]
    private string _name = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDescription))]
    private string _description = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAuthor), nameof(HasMetadata))]
    private string _author = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLicense), nameof(HasMetadata))]
    private string _license = "";

    [ObservableProperty]
    private string? _previewImageBlobId;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPreviewImage))]
    private Uri? _previewImageUri;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDelete), nameof(CanSetActive), nameof(ActiveAutomationName))]
    private bool _isActive;

    private bool _usesExplicitDeleteProtection;
    private bool _isProtectedFromDeletion;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAssignedMonitorBadge), nameof(ActiveAutomationName))]
    private string _assignedMonitorBadgeText = "";

    [ObservableProperty]
    private string _setActiveActionText = "设为锁屏";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLoaded), nameof(CanInteract), nameof(ActiveAutomationName))]
    private bool _isLoading;

    public bool IsLoaded => !IsLoading;
    public bool CanInteract => !IsLoading;
    public bool HasDescription => !string.IsNullOrWhiteSpace(Description);
    public bool HasAuthor => !string.IsNullOrWhiteSpace(Author);
    public bool HasLicense => !string.IsNullOrWhiteSpace(License);
    public bool HasMetadata => HasAuthor || HasLicense;
    public bool HasPreviewImage => PreviewImageUri != null;
    public bool HasAssignedMonitorBadge => !string.IsNullOrWhiteSpace(AssignedMonitorBadgeText);
    public bool CanDelete => _usesExplicitDeleteProtection ? !_isProtectedFromDeletion : !IsActive;
    public bool CanSetActive => !IsActive;
    public string ActiveAutomationName => IsLoading
        ? "正在加载场景"
        : HasAssignedMonitorBadge
            ? $"{Name}（{AssignedMonitorBadgeText}）"
            : IsActive ? $"{Name}（当前锁屏）" : Name;

    internal void SetDeleteProtection(bool useExplicitProtection, bool isProtected)
    {
        if (_usesExplicitDeleteProtection == useExplicitProtection && _isProtectedFromDeletion == isProtected)
        {
            return;
        }

        _usesExplicitDeleteProtection = useExplicitProtection;
        _isProtectedFromDeletion = isProtected;
        OnPropertyChanged(nameof(CanDelete));
    }
}
