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
        get => (int)Settings.BaseValues.Stretch;
        set
        {
            if (Enum.IsDefined(typeof(Stretch), value) && (int)Settings.BaseValues.Stretch != value)
            {
                Settings.BaseValues.Stretch = (Stretch)value;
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
            _observedSettings.BaseValues.PropertyChanged -= OnSettingsPropertyChanged;
        }

        _observedSettings = settings;
        if (_observedSettings != null)
        {
            _observedSettings.BaseValues.PropertyChanged += OnSettingsPropertyChanged;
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
        if (SettingsInternal is not VideoComponentSettings { BaseValues: var values } || string.IsNullOrWhiteSpace(values.BlobId))
        {
            VideoStatusText.Text = "尚未选择视频";
            ClearVideoButton.Visibility = Visibility.Collapsed;
            return;
        }

        VideoStatusText.Text = !string.IsNullOrWhiteSpace(values.FileName)
            ? values.FileName
            : $"已导入视频（{values.BlobId[..Math.Min(8, values.BlobId.Length)]}）";
        ClearVideoButton.Visibility = Visibility.Visible;
    }

    private void OnVideoBlobPicked(object? sender, string fileName)
    {
        ClearError();
        if (SettingsInternal is VideoComponentSettings { BaseValues: var values })
        {
            values.FileName = fileName;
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
        if (SettingsInternal is VideoComponentSettings { BaseValues: var values })
        {
            values.BlobId = null;
            values.FileName = null;
        }

        UpdateVideoStatus();
    }

    private void ClearError()
    {
        VideoErrorText.Text = string.Empty;
        VideoErrorText.Visibility = Visibility.Collapsed;
    }
}
