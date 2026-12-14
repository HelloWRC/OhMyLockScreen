using System.ComponentModel;
using System.Globalization;
using OhMyLockScreen.Models.Scene;
using OhMyLockScreen.Shared.Attributes.Scene;
using OhMyLockScreen.Shared.Abstractions.Controls;
using Windows.UI.Xaml;

namespace OhMyLockScreen.Controls.Components;

[ComponentInfo(Id, "日期", FluentIcons.Common.Icon.Calendar, "显示当前日期。")]
[ComponentDefaultFeatures(typeof(DateDefaultFeaturesProvider))]
public sealed partial class DateComponent : DateComponentBase, ITextStyleTarget
{
    public const string Id = "omls.components.date";
    public FrameworkElement TextElement => TextContent;
    private static readonly CultureInfo DateCulture = CultureInfo.GetCultureInfo("zh-CN");
    private readonly TimeProvider _timeProvider;
    private readonly DispatcherTimer _timer = new()
    {
        Interval = TimeSpan.FromMinutes(1)
    };
    private readonly DisplayTimeZoneResolver _timeZoneResolver = new();
    private DateComponentSettings? _observed;
    private bool _loaded;

    public string DisplayText { get; private set; } = "";

    public DateComponent(TimeProvider timeProvider)
    {
        _timeProvider = timeProvider;
        InitializeComponent();
        _timer.Tick += OnTick;
    }

    protected override void OnSettingsChanged()
    {
        Bindings.Update();
        ObserveSettings();
        Refresh();
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        _loaded = true;
        ObserveSettings();
        Refresh();
        _timer.Start();
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        if (IsLoaded)
        {
            return;
        }

        _loaded = false;
        _timer.Stop();
        ObserveSettings();
    }

    private void ObserveSettings()
    {
        if (_observed != null)
        {
            _observed.PropertyChanged -= OnPropertyChanged;
        }

        _observed = _loaded ? Settings : null;
        if (_observed != null)
        {
            _observed.PropertyChanged += OnPropertyChanged;
        }
    }

    private void OnPropertyChanged(object? sender, PropertyChangedEventArgs args) => Refresh();
    private void OnTick(object? sender, object args) => Refresh();

    private void Refresh()
    {
        var now = _timeZoneResolver.GetNow(_timeProvider, Settings.UseCustomTimeZone, Settings.TimeZoneId);
        DateComponentSettings.TryFormatDate(now, Settings.Format, DateCulture, out var text);
        if (DisplayText != text)
        {
            DisplayText = text;
            OnPropertyChanged(nameof(DisplayText));
        }
    }
}
