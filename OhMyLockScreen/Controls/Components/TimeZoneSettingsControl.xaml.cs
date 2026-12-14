using System.Collections.ObjectModel;
using System.ComponentModel;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace OhMyLockScreen.Controls.Components;

public sealed class TimeZoneChoice(string id, string displayName)
{
    public string Id { get; } = id;
    public string DisplayName { get; } = displayName;
}

public sealed partial class TimeZoneSettingsControl : UserControl, INotifyPropertyChanged
{
    public static readonly DependencyProperty UseCustomTimeZoneProperty = DependencyProperty.Register(
        nameof(UseCustomTimeZone), typeof(bool), typeof(TimeZoneSettingsControl), new PropertyMetadata(false));

    public static readonly DependencyProperty TimeZoneIdProperty = DependencyProperty.Register(
        nameof(TimeZoneId), typeof(string), typeof(TimeZoneSettingsControl),
        new PropertyMetadata("", OnTimeZoneIdChanged));

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<TimeZoneChoice> TimeZones { get; } = [];

    public bool UseCustomTimeZone
    {
        get => (bool)GetValue(UseCustomTimeZoneProperty);
        set => SetValue(UseCustomTimeZoneProperty, value);
    }

    public string TimeZoneId
    {
        get => (string)GetValue(TimeZoneIdProperty);
        set => SetValue(TimeZoneIdProperty, value);
    }

    public string SelectedTimeZoneId
    {
        get
        {
            var id = TimeZoneId;
            if (string.IsNullOrWhiteSpace(id))
            {
                return "";
            }

            if (TimeZones.Any(choice => string.Equals(choice.Id, id, StringComparison.Ordinal)))
            {
                return id;
            }

            if (TimeZoneInfo.TryFindSystemTimeZoneById(id, out var resolved)
                && TimeZones.Any(choice => string.Equals(choice.Id, resolved.Id, StringComparison.Ordinal)))
            {
                return resolved.Id;
            }

            return id;
        }
        set
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            if (!string.Equals(TimeZoneId, value, StringComparison.Ordinal))
            {
                TimeZoneId = value;
            }
        }
    }

    public TimeZoneSettingsControl()
    {
        foreach (var timeZone in TimeZoneInfo.GetSystemTimeZones())
        {
            TimeZones.Add(new TimeZoneChoice(timeZone.Id, timeZone.DisplayName));
        }

        InitializeComponent();
    }

    private static void OnTimeZoneIdChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var control = (TimeZoneSettingsControl)sender;
        control.EnsureTimeZoneChoice(args.NewValue as string);
        control.OnPropertyChanged(nameof(SelectedTimeZoneId));
    }

    private bool? ToNullable(bool value) => value;

    private void SetUseCustomTimeZone(bool? value) => UseCustomTimeZone = value == true;

    private void OnUseCustomTimeZoneChecked(object sender, RoutedEventArgs args)
    {
        if (string.IsNullOrWhiteSpace(TimeZoneId))
        {
            TimeZoneId = TimeZoneInfo.Local.Id;
        }

        EnsureTimeZoneChoice(TimeZoneId);
        OnPropertyChanged(nameof(SelectedTimeZoneId));
    }

    private void EnsureTimeZoneChoice(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)
            || TimeZones.Any(choice => string.Equals(choice.Id, id, StringComparison.Ordinal)))
        {
            return;
        }

        if (TimeZoneInfo.TryFindSystemTimeZoneById(id, out var resolved)
            && TimeZones.Any(choice => string.Equals(choice.Id, resolved.Id, StringComparison.Ordinal)))
        {
            return;
        }

        TimeZones.Add(new TimeZoneChoice(id, id));
    }

    private void OnPropertyChanged(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
