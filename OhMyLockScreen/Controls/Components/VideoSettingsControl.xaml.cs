using System.ComponentModel;
using OhMyLockScreen.Models.Scene;
using OhMyLockScreen.Services.Scene;
using Windows.UI.Xaml;
using Stretch = Windows.UI.Xaml.Media.Stretch;

namespace OhMyLockScreen.Controls.Components;

public sealed partial class VideoSettingsControl : VideoSettingsControlBase
{
    private VideoComponentSettings? _observedSettings;

    public VideoSettingsControl()
    {
        InitializeComponent();
        VideoPicker.FileTypes = SceneMediaImport.VideoExtensions;
    }

    public int StretchIndex
    {
        get => (int)Settings.Stretch;
        set
        {
            if (Enum.IsDefined(typeof(Stretch), value) && (int)Settings.Stretch != value)
            {
                Settings.Stretch = (Stretch)value;
            }
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        ObserveSettings(SettingsInternal as VideoComponentSettings);
        SyncFromSettings();
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        if (IsLoaded)
        {
            return;
        }

        ObserveSettings(null);
        VideoPicker.InvalidateSelection();
    }

    private void ObserveSettings(VideoComponentSettings? settings)
    {
        if (_observedSettings != null)
        {
            _observedSettings.PropertyChanged -= OnSettingsPropertyChanged;
        }

        _observedSettings = settings;
        if (_observedSettings != null)
        {
            _observedSettings.PropertyChanged += OnSettingsPropertyChanged;
        }
    }

    private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (string.IsNullOrEmpty(args.PropertyName) || args.PropertyName == nameof(VideoComponentSettings.Stretch))
        {
            OnPropertyChanged(nameof(StretchIndex));
        }

        if (string.IsNullOrEmpty(args.PropertyName)
            || args.PropertyName is nameof(VideoComponentSettings.BlobId) or nameof(VideoComponentSettings.FileName))
        {
            UpdateVideoStatus();
        }
    }

    private void SyncFromSettings()
    {
        OnPropertyChanged(nameof(StretchIndex));
        ClearError();
        UpdateVideoStatus();
    }

    private void UpdateVideoStatus()
    {
        if (SettingsInternal is not VideoComponentSettings settings || string.IsNullOrWhiteSpace(settings.BlobId))
        {
            VideoStatusText.Text = "尚未选择视频";
            ClearVideoButton.Visibility = Visibility.Collapsed;
            return;
        }

        VideoStatusText.Text = !string.IsNullOrWhiteSpace(settings.FileName)
            ? settings.FileName
            : $"已导入视频（{settings.BlobId[..Math.Min(8, settings.BlobId.Length)]}）";
        ClearVideoButton.Visibility = Visibility.Visible;
    }

    private void OnVideoBlobPicked(object? sender, string fileName)
    {
        ClearError();
        if (SettingsInternal is VideoComponentSettings settings)
        {
            settings.FileName = fileName;
        }

        UpdateVideoStatus();
    }

    private void OnVideoPickFailed(object? sender, Exception exception)
    {
        VideoErrorText.Text = $"导入视频失败：{exception.Message}";
        VideoErrorText.Visibility = Visibility.Visible;
    }

    private void OnClearVideoClick(object sender, RoutedEventArgs args)
    {
        ClearError();
        VideoPicker.InvalidateSelection();
        if (SettingsInternal is VideoComponentSettings settings)
        {
            settings.BlobId = null;
            settings.FileName = null;
        }

        UpdateVideoStatus();
    }

    private void ClearError()
    {
        VideoErrorText.Text = string.Empty;
        VideoErrorText.Visibility = Visibility.Collapsed;
    }
}
