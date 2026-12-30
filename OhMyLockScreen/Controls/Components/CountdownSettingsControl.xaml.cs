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

    private CountdownComponentSettings.BaseValueView Values => Settings.BaseValues;

    private void SetStartDate(DateTimeOffset? date) =>
        Values.StartTime = (date?.Date ?? Values.StartTime.Date) + Values.StartTime.TimeOfDay;

    private void SetEndDate(DateTimeOffset? date) =>
        Values.EndTime = (date?.Date ?? Values.EndTime.Date) + Values.EndTime.TimeOfDay;

    private void SetCycleDate(DateTimeOffset? date) =>
        Values.CycleStartTime = (date?.Date ?? Values.CycleStartTime.Date) + Values.CycleStartTime.TimeOfDay;

    private void SetStartTime(TimeSpan time) => Values.StartTime = Values.StartTime.Date + time;
    private void SetEndTime(TimeSpan time) => Values.EndTime = Values.EndTime.Date + time;
    private void SetCycleTime(TimeSpan time) => Values.CycleStartTime = Values.CycleStartTime.Date + time;

    private string DurationText(TimeSpan value) => value.ToString("c", CultureInfo.InvariantCulture);

    private void OnDurationLostFocus(object sender, RoutedEventArgs args)
    {
        var box = (TextBox)sender;
        if (TimeSpan.TryParseExact(box.Text.Trim(), "c", CultureInfo.InvariantCulture, out var duration)
            && duration >= TimeSpan.Zero && (box != Duration || duration > TimeSpan.Zero))
        {
            if (box == Duration)
            {
                Values.CycleDuration = duration;
            }
            else if (box == BeforeDuration)
            {
                Values.CycleBeforeDuration = duration;
            }
            else
            {
                Values.CycleAfterDuration = duration;
            }
        }

        box.Text = DurationText(box == Duration ? Values.CycleDuration :
            box == BeforeDuration ? Values.CycleBeforeDuration : Values.CycleAfterDuration);
    }
}
