using Microsoft.Extensions.DependencyInjection;
using OhMyLockScreen.Controls.Components;
using OhMyLockScreen.Models.Features.Appearance;
using OhMyLockScreen.Models.Scene;
using OhMyLockScreen.Shared.Extensions.Scene;
using OhMyLockScreen.Shared.Helpers;
using OhMyLockScreen.Shared.Helpers.Serialization;
using OhMyLockScreen.Shared.Helpers.UI;
using OhMyLockScreen.Shared.Models.Scene;
using OhMyLockScreen.Shared.Services.Scene;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media;

internal static class CountdownTests
{
    public static void Run(Action<string, Action> run)
    {
        var now = new DateTime(2026, 12, 13, 12, 0, 0);
        run("Countdown formats total units, components and percentages without changing unknown tokens", () =>
        {
            var remaining = new TimeSpan(1, 2, 3, 4, 5);
            var settings = new CountdownComponentSettings { StartTime = now - remaining, EndTime = now + remaining };
            var value = CountdownValue.Calculate(settings, now);
            Check(value.Format("%D %H %M %S %X") == "2 27 1564 93785 93784005");
            Check(value.Format("%d天 %h:%m:%s.%x %?") == "1天 2:03:04.005 %?");
            Check(value.Format("%P %p %L") == "50 % 50.00 % 50 %");
            Check(CountdownValue.Calculate(settings, settings.StartTime.AddDays(-1)).ElapsedRatio == 0);
            Check(CountdownValue.Calculate(settings, settings.EndTime.AddDays(1)) == new CountdownValue(TimeSpan.Zero, 1, 0));
            settings.EndTime = settings.StartTime;
            Check(CountdownValue.Calculate(settings, now) == default);
        });

        run("Countdown day and week roll over at local midnight with a configurable start day", () =>
        {
            var settings = new CountdownComponentSettings { Source = CountdownSource.Today };
            Check(CountdownValue.Calculate(settings, now).Remaining == TimeSpan.FromHours(12));
            Check(CountdownValue.Calculate(settings, now.Date).Remaining == TimeSpan.FromDays(1));
            settings.Source = CountdownSource.Week;
            Check(CountdownValue.Calculate(settings, now).Remaining == TimeSpan.FromHours(12));
            Check(CountdownValue.Calculate(settings, now.Date.AddDays(1)).Remaining == TimeSpan.FromDays(7));
            settings.WeekStart = DayOfWeek.Sunday;
            Check(CountdownValue.Calculate(settings, now).Remaining == TimeSpan.FromDays(6.5));
        });

        run("Countdown cycles include idle phases and stop after exactly the configured count", () =>
        {
            var settings = new CountdownComponentSettings
            {
                Source = CountdownSource.Cycle,
                CycleStartTime = now,
                CycleDuration = TimeSpan.FromSeconds(10),
                AdvancedCycleTiming = true,
                CycleBeforeDuration = TimeSpan.FromSeconds(2),
                CycleAfterDuration = TimeSpan.FromSeconds(3),
                LimitCycles = true,
                CycleCount = 2
            };
            CountdownValue At(int seconds) => CountdownValue.Calculate(settings, now.AddSeconds(seconds));
            Check(At(-1) == At(0) && At(0).Remaining.TotalSeconds == 12);
            Check(At(1).ElapsedRatio == 0 && At(7).RemainingRatio == 0.5);
            Check(At(12).Remaining == TimeSpan.Zero && At(14).ElapsedRatio == 1);
            Check(At(15) == At(0) && At(27) == At(30) && At(60).ElapsedRatio == 1);
            settings.AdvancedCycleTiming = false;
            Check(At(10).Remaining.TotalSeconds == 10 && At(20).Remaining == TimeSpan.Zero);
            settings.LimitCycles = false;
            Check(At(20) == At(0));
            settings.CycleDuration = TimeSpan.Zero;
            Check(At(20) == default);
        });

        run("Countdown registration, text defaults, brushes and overrides survive scene copies", () =>
        {
            var services = new ServiceCollection();
            services.AddComponent<CountdownComponent, CountdownSettingsControl>();
            using var provider = services.BuildServiceProvider();
            var model = provider.GetRequiredService<ComponentRegistryService>().Find(CountdownComponent.Id)!.CreateSettings();
            var settings = model.GetSettings<CountdownComponentSettings>();
            Check(settings.EndTime - settings.StartTime == TimeSpan.FromDays(14));
            Check(model.Features.Single().GetSettings<TextFeatureSettings>().FontSize == 16);
            Check(settings.CustomizeEventNameText && settings.IsEventNameBold
                && settings.CustomizeCountdownText && settings.IsCountdownBold
                && !settings.CustomizeConnectorsText && !settings.IsConnectorsBold
                && !settings.EmphasizeEventName && !settings.EmphasizeCountdown && !settings.EmphasizeConnectors);
            var legacy = System.Text.Json.JsonSerializer.Deserialize<CountdownComponentSettings>("{}")!;
            Check(legacy.CustomizeEventNameText && legacy.IsEventNameBold
                && legacy.CustomizeCountdownText && legacy.IsCountdownBold
                && !legacy.CustomizeConnectorsText && !legacy.IsConnectorsBold);
            settings.CustomizeEventNameText = false;
            settings.IsEventNameBold = false;
            settings.EmphasizeEventName = true;
            settings.CustomizeCountdownText = false;
            settings.IsCountdownBold = false;
            settings.EmphasizeCountdown = true;
            settings.CustomizeConnectorsText = true;
            settings.ConnectorsFontSize = 18;
            settings.IsConnectorsBold = true;
            settings.EmphasizeConnectors = true;
            settings.EventNameFontSize = 21;
            settings.CountdownFontSize = 42;
            settings.ProgressMode = CountdownProgressMode.Ring;
            settings.Multiline = true;
            var image = new ImageBrush();
            var blob = new string('a', 64);
            SceneImageBrush.SetBlobId(image, blob);
            settings.AccentBrush = image;
            AutoJsonPolymorphicRegistrationHelper.DiscoverAndRegisterForAssembly(typeof(CountdownComponentSettings).Assembly);
            var scene = new SceneSettings { Layers = [new LayerSettings { Children = [model] }] };
            var copy = ConfigureFileHelper.CopyObject(scene).Layers.Single().Children.Single().GetSettings<CountdownComponentSettings>();
            Check(!copy.CustomizeEventNameText && !copy.IsEventNameBold && copy.EmphasizeEventName
                && !copy.CustomizeCountdownText && !copy.IsCountdownBold && copy.EmphasizeCountdown
                && copy.CustomizeConnectorsText && copy.IsConnectorsBold && copy.EmphasizeConnectors);
            Check(copy is { EventNameFontSize: 21, CountdownFontSize: 42, ConnectorsFontSize: 18, Multiline: true,
                ProgressMode: CountdownProgressMode.Ring, AccentBrush: ImageBrush });
            Check(!ReferenceEquals(copy.AccentBrush, image) && SceneImageBrush.GetBlobId((ImageBrush)copy.AccentBrush!) == blob);
        });

        run("Countdown follows late acrylic inheritance, reuses the copy and restores native foreground", () =>
        {
            var component = new CountdownComponent(new TestClock(now));
            component.SetSettings(new CountdownComponentSettings());
            var prefix = component.Prefix;
            component.Load();
            var acrylic = new AcrylicBrush { TintOpacity = 0.75 };
            component.Foreground = acrylic;
            component.RaiseLayoutUpdated();
            var copy = prefix.Foreground;
            Check(copy is AcrylicBrush { TintOpacity: 0.75 } && !ReferenceEquals(copy, acrylic));
            component.RaiseLayoutUpdated();
            Check(ReferenceEquals(prefix.Foreground, copy));
            component.RaiseStaleUnloadForTest();
            component.Foreground = new SolidColorBrush();
            component.RaiseLayoutUpdated();
            Check(prefix.ReadLocalValue(Windows.UI.Xaml.Controls.TextBlock.ForegroundProperty) == DependencyProperty.UnsetValue);
            component.Unload();
            component.Foreground = acrylic;
            component.RaiseLayoutUpdated();
            Check(prefix.Foreground == null);
            component.Load();
            Check(prefix.Foreground is AcrylicBrush { TintOpacity: 0.75 });
            component.Unload();
        });

        run("Countdown refreshes on edit, inverts progress and releases subscriptions on unload", () =>
        {
            var clock = new TestClock(now);
            var settings = new CountdownComponentSettings { StartTime = now.AddHours(-1), EndTime = now.AddHours(3) };
            var component = new CountdownComponent(clock);
            component.SetSettings(settings);
            component.Load();
            var timer = DispatcherTimer.LastCreated!;
            Check(component.DisplayText == "1天" && component.Progress == 25 && timer.IsEnabled);
            settings.Format = "%h:%m:%s.%x";
            settings.InvertProgress = true;
            Check(component.DisplayText == "3:00:00.000" && component.Progress == 75 && timer.Interval.TotalMilliseconds < 100);
            clock.Now = now.AddMilliseconds(5);
            timer.Advance();
            Check(component.DisplayText == "2:59:59.995");
            component.Unload();
            settings.Format = "%H";
            Check(!timer.IsEnabled && component.DisplayText == "2:59:59.995");
            component.Load();
            Check(timer.TickSubscribers == 1 && timer.Interval.TotalSeconds == 1 && component.DisplayText == "3");
            component.Unload();
        });

        run("Countdown text customization and emphasis work independently for event name, countdown and connectors", () =>
        {
            var settings = new CountdownComponentSettings();
            var accent = new SolidColorBrush();
            settings.AccentBrush = accent;
            var component = new CountdownComponent(new TestClock(now));
            component.SetSettings(settings);
            component.Load();

            Check(component.EventText.FontSize == 16 && component.EventText.FontWeight.Weight == 700);
            Check(component.ValueText.FontSize == 16 && component.ValueText.FontWeight.Weight == 700);
            Check(component.Prefix.ReadLocalValue(Windows.UI.Xaml.Controls.TextBlock.FontSizeProperty) == DependencyProperty.UnsetValue);
            Check(component.ConnectorText.ReadLocalValue(Windows.UI.Xaml.Controls.TextBlock.FontSizeProperty) == DependencyProperty.UnsetValue);

            settings.CustomizeEventNameText = false;
            settings.EmphasizeEventName = true;
            Check(component.EventText.ReadLocalValue(Windows.UI.Xaml.Controls.TextBlock.FontSizeProperty) == DependencyProperty.UnsetValue
                && component.EventText.ReadLocalValue(Windows.UI.Xaml.Controls.TextBlock.FontWeightProperty) == DependencyProperty.UnsetValue
                && ReferenceEquals(component.EventText.Foreground, accent));

            settings.CustomizeCountdownText = true;
            settings.IsCountdownBold = false;
            settings.CountdownFontSize = 28;
            Check(component.ValueText.FontSize == 28 && component.ValueText.FontWeight.Weight == 400
                && component.ValueText.ReadLocalValue(Windows.UI.Xaml.Controls.TextBlock.ForegroundProperty) == DependencyProperty.UnsetValue);

            settings.CustomizeConnectorsText = true;
            settings.ConnectorsFontSize = 20;
            settings.IsConnectorsBold = true;
            settings.EmphasizeConnectors = true;
            Check(component.Prefix.FontSize == 20 && component.Prefix.FontWeight.Weight == 700
                && component.ConnectorText.FontSize == 20 && component.ConnectorText.FontWeight.Weight == 700
                && ReferenceEquals(component.Prefix.Foreground, accent) && ReferenceEquals(component.ConnectorText.Foreground, accent));

            settings.CustomizeConnectorsText = false;
            Check(component.Prefix.ReadLocalValue(Windows.UI.Xaml.Controls.TextBlock.FontSizeProperty) == DependencyProperty.UnsetValue
                && component.ConnectorText.ReadLocalValue(Windows.UI.Xaml.Controls.TextBlock.FontWeightProperty) == DependencyProperty.UnsetValue
                && ReferenceEquals(component.Prefix.Foreground, accent));

            component.Unload();
        });
    }

    private static void Check(bool condition, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(condition))] string? expression = null)
    {
        if (!condition)
        {
            throw new InvalidOperationException(expression);
        }
    }

    private sealed class TestClock(DateTime now) : TimeProvider
    {
        public DateTime Now { get; set; } = now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
        public override DateTimeOffset GetUtcNow() => new(Now, TimeSpan.Zero);
    }
}
