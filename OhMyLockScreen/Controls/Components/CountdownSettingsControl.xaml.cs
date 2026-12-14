using System.Globalization;
using OhMyLockScreen.Models.Scene;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace OhMyLockScreen.Controls.Components;

public sealed partial class CountdownSettingsControl : CountdownSettingsControlBase
{
    public CountdownSettingsControl() => InitializeComponent();

    protected override void OnSettingsChanged() => Bindings.Update();

    private Visibility IsFixed(CountdownSource source) =>
        source == CountdownSource.Fixed ? Visibility.Visible : Visibility.Collapsed;

    private Visibility IsCycle(CountdownSource source) =>
        source == CountdownSource.Cycle ? Visibility.Visible : Visibility.Collapsed;

    private Visibility IsWeek(CountdownSource source) =>
        source == CountdownSource.Week ? Visibility.Visible : Visibility.Collapsed;

    private Visibility HasProgress(CountdownProgressMode mode) =>
        mode == CountdownProgressMode.None ? Visibility.Collapsed : Visibility.Visible;

    private Visibility ConnectorVisibility(bool compact) =>
        compact ? Visibility.Collapsed : Visibility.Visible;

    private DateTimeOffset? DatePart(DateTime value) => new DateTimeOffset(value.Date);
    private TimeSpan TimePart(DateTime value) => value.TimeOfDay;

    private void SetStartDate(DateTimeOffset? date) =>
        Settings.StartTime = (date?.Date ?? Settings.StartTime.Date) + Settings.StartTime.TimeOfDay;

    private void SetEndDate(DateTimeOffset? date) =>
        Settings.EndTime = (date?.Date ?? Settings.EndTime.Date) + Settings.EndTime.TimeOfDay;

    private void SetCycleDate(DateTimeOffset? date) =>
        Settings.CycleStartTime = (date?.Date ?? Settings.CycleStartTime.Date) + Settings.CycleStartTime.TimeOfDay;

    private void SetStartTime(TimeSpan time) => Settings.StartTime = Settings.StartTime.Date + time;
    private void SetEndTime(TimeSpan time) => Settings.EndTime = Settings.EndTime.Date + time;
    private void SetCycleTime(TimeSpan time) => Settings.CycleStartTime = Settings.CycleStartTime.Date + time;

    private string DurationText(TimeSpan value) => value.ToString("c", CultureInfo.InvariantCulture);

    private void OnDurationLostFocus(object sender, RoutedEventArgs args)
    {
        var box = (TextBox)sender;
        if (TimeSpan.TryParseExact(box.Text.Trim(), "c", CultureInfo.InvariantCulture, out var duration)
            && duration >= TimeSpan.Zero && (box != Duration || duration > TimeSpan.Zero))
        {
            if (box == Duration)
            {
                Settings.CycleDuration = duration;
            }
            else if (box == BeforeDuration)
            {
                Settings.CycleBeforeDuration = duration;
            }
            else
            {
                Settings.CycleAfterDuration = duration;
            }
        }

        box.Text = DurationText(box == Duration ? Settings.CycleDuration :
            box == BeforeDuration ? Settings.CycleBeforeDuration : Settings.CycleAfterDuration);
    }
}
