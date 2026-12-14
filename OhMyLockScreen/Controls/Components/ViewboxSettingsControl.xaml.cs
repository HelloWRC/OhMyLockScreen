using System.ComponentModel;
using CommunityToolkit.WinUI.Controls;
using OhMyLockScreen.Models.Scene;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using AlignmentX = Windows.UI.Xaml.Media.AlignmentX;
using AlignmentY = Windows.UI.Xaml.Media.AlignmentY;
using Stretch = Windows.UI.Xaml.Media.Stretch;

namespace OhMyLockScreen.Controls.Components;

public sealed partial class ViewboxSettingsControl : ViewboxSettingsControlBase
{
    private bool _loaded;
    private bool _updatingAlignment;
    private ViewboxComponentSettings? _subscribedSettings;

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

    public int StretchDirectionIndex
    {
        get => (int)Settings.StretchDirection;
        set
        {
            if (Enum.IsDefined(typeof(StretchDirection), value) && (int)Settings.StretchDirection != value)
            {
                Settings.StretchDirection = (StretchDirection)value;
            }
        }
    }

    public int AlignmentXIndex => (int)Settings.AlignmentX;

    public int AlignmentYIndex => (int)Settings.AlignmentY;

    public ViewboxSettingsControl() => InitializeComponent();

    protected override void OnSettingsChanged()
    {
        DetachSettings();
        if (_loaded)
        {
            AttachSettings();
        }

        RefreshBoundProperties();
        Bindings.Update();
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        _loaded = true;
        AttachSettings();
        RefreshBoundProperties();
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        if (IsLoaded)
        {
            return;
        }

        _loaded = false;
        DetachSettings();
    }

    private void OnAlignmentXSelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_updatingAlignment || sender is not Segmented { SelectedIndex: var index } || !Enum.IsDefined(typeof(AlignmentX), index))
        {
            return;
        }

        var value = (AlignmentX)index;
        if (Settings.AlignmentX != value)
        {
            Settings.AlignmentX = value;
        }
    }

    private void OnAlignmentYSelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_updatingAlignment || sender is not Segmented { SelectedIndex: var index } || !Enum.IsDefined(typeof(AlignmentY), index))
        {
            return;
        }

        var value = (AlignmentY)index;
        if (Settings.AlignmentY != value)
        {
            Settings.AlignmentY = value;
        }
    }

    private void AttachSettings()
    {
        if (ReferenceEquals(_subscribedSettings, Settings))
        {
            return;
        }

        DetachSettings();
        _subscribedSettings = Settings;
        _subscribedSettings.PropertyChanged += OnSettingsPropertyChanged;
    }

    private void DetachSettings()
    {
        if (_subscribedSettings == null)
        {
            return;
        }

        _subscribedSettings.PropertyChanged -= OnSettingsPropertyChanged;
        _subscribedSettings = null;
    }

    private void RefreshBoundProperties()
    {
        _updatingAlignment = true;
        try
        {
            OnPropertyChanged(nameof(StretchIndex));
            OnPropertyChanged(nameof(StretchDirectionIndex));
            OnPropertyChanged(nameof(AlignmentXIndex));
            OnPropertyChanged(nameof(AlignmentYIndex));
        }
        finally
        {
            _updatingAlignment = false;
        }
    }

    private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (string.IsNullOrEmpty(args.PropertyName) || args.PropertyName == nameof(ViewboxComponentSettings.Stretch))
        {
            OnPropertyChanged(nameof(StretchIndex));
        }

        if (string.IsNullOrEmpty(args.PropertyName) || args.PropertyName == nameof(ViewboxComponentSettings.StretchDirection))
        {
            OnPropertyChanged(nameof(StretchDirectionIndex));
        }

        if (string.IsNullOrEmpty(args.PropertyName)
            || args.PropertyName is nameof(ViewboxComponentSettings.AlignmentX) or nameof(ViewboxComponentSettings.AlignmentY))
        {
            _updatingAlignment = true;
            try
            {
                if (string.IsNullOrEmpty(args.PropertyName) || args.PropertyName == nameof(ViewboxComponentSettings.AlignmentX))
                {
                    OnPropertyChanged(nameof(AlignmentXIndex));
                }

                if (string.IsNullOrEmpty(args.PropertyName) || args.PropertyName == nameof(ViewboxComponentSettings.AlignmentY))
                {
                    OnPropertyChanged(nameof(AlignmentYIndex));
                }
            }
            finally
            {
                _updatingAlignment = false;
            }
        }
    }
}
