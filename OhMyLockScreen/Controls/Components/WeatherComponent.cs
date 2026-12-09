// Layout adapted from ClassIsland's WeatherComponent.axaml, GPL-3.0.
using System.ComponentModel;
using System.Globalization;
using FluentIcons.Common;
using OhMyLockScreen.Controls.Weather;
using OhMyLockScreen.Models.Scene;
using OhMyLockScreen.Services;
using OhMyLockScreen.Shared.Abstractions.Controls;
using OhMyLockScreen.Shared.Abstractions.Controls.Scene;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Abstractions.Services.Weather;
using OhMyLockScreen.Shared.Attributes.Scene;
using OhMyLockScreen.Shared.Controls.Scene;
using OhMyLockScreen.Shared.Controls.Weather;
using OhMyLockScreen.Shared.Helpers.UI;
using OhMyLockScreen.Shared.Models.FeatureHost;
using OhMyLockScreen.Shared.Models.Weather;
using Windows.Foundation;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Automation;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Toolkit = CommunityToolkit.WinUI.Controls;

namespace OhMyLockScreen.Controls.Components;

[ComponentInfo(Id, "天气简报", Icon.WeatherSunny, "显示当前的天气概况和气象预警。")]
[ComponentDefaultFeatures(typeof(WeatherDefaultFeaturesProvider))]
public sealed class WeatherComponent : ComponentBase<WeatherComponentSettings>, ITextStyleTarget
{
    public const string Id = "omls.components.weather";
    private readonly IWeatherService _weather;
    private readonly SettingsService _settingsService;
    private readonly CoreDispatcher _dispatcher;
    private readonly WeatherLayoutPanel _root;
    private readonly ContentControl _symbol = new()
    {
        VerticalAlignment = VerticalAlignment.Stretch,
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        VerticalContentAlignment = VerticalAlignment.Stretch
    };
    private readonly TextBlock _text = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Toolkit.WrapPanel _alerts = new()
    {
        Orientation = Orientation.Horizontal,
        HorizontalSpacing = WeatherScaleMetrics.DefaultAlertHorizontalSpacing,
        VerticalSpacing = WeatherScaleMetrics.DefaultAlertVerticalSpacing,
        VerticalAlignment = VerticalAlignment.Center
    };
    private readonly TextBlock _rainText = new() { FontSize = WeatherScaleMetrics.DefaultSecondaryFontSize, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _updated = new() { FontSize = WeatherScaleMetrics.DefaultSecondaryFontSize, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _rain = new()
    {
        Padding = new Thickness(WeatherScaleMetrics.DefaultRainHorizontalPadding, 0, WeatherScaleMetrics.DefaultRainHorizontalPadding, 0),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(WeatherScaleMetrics.DefaultPillCornerRadius),
        VerticalAlignment = VerticalAlignment.Center
    };
    private readonly StackPanel _rainContent = new() { Orientation = Orientation.Horizontal, Spacing = WeatherScaleMetrics.DefaultRainContentSpacing };
    private readonly TextBlock _rainIcon = WeatherVisuals.Lucide("\ue092", WeatherScaleMetrics.DefaultRainIconFontSize);
    private Brush? _lastForeground;
    private double _appliedFontSize = double.NaN;
    private WeatherScaleMetrics _metrics = WeatherScaleMetrics.FromScale(1);
    private ComponentPresenter? _presenter;
    private long _presenterHeightCallback;
    private long _presenterVerticalAlignmentCallback;
    private WeatherComponentSettings? _observed;
    private IReadOnlyList<WeatherAlert> _shownAlerts = [];
    private WeatherAlertTextMode _shownAlertMode;
    private (WeatherSummaryKind Kind, string? Code, string? Wind, string? Aqi, WeatherIconTemplateRegistryInfo? Template, ElementTheme Theme)? _shownIcon;
    private Windows.UI.Color? _rainColor;
    private int _generation;
    private bool _loaded;

    public WeatherComponent(IWeatherService weather, SettingsService settingsService)
    {
        _weather = weather;
        _settingsService = settingsService;
        _dispatcher = Dispatcher;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        _rainContent.Children.Add(_rainIcon);
        _rainContent.Children.Add(_rainText);
        _rain.Child = _rainContent;
        _root = new WeatherLayoutPanel(this, _symbol, _text, _alerts, _rain, _updated);
        Content = _root;
        RegisterPropertyChangedCallback(FontSizeProperty, (_, _) => OnFontSizeChanged());
        ActualThemeChanged += (_, _) => { if (_loaded) Render(); };
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public FrameworkElement TextElement => _text;

    protected override void OnSettingsChanged()
    {
        ObserveSettings();
        Render();
    }

    protected override void OnIsEditingChanged() => Render();

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        if (_loaded) return;
        _loaded = true;
        LayoutUpdated += OnPresentationLayoutUpdated;
        ObservePresenterLayout();
        ++_generation;
        _weather.PropertyChanged += OnValueChanged;
        ObserveSettings();
        SyncFontSize();
        Render();
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        if (IsLoaded)
        {
            return;
        }

        _loaded = false;
        LayoutUpdated -= OnPresentationLayoutUpdated;
        UnobservePresenterLayout();
        ++_generation;
        _weather.PropertyChanged -= OnValueChanged;
        ObserveSettings();
    }

    private void ObserveSettings()
    {
        if (_observed != null) _observed.PropertyChanged -= OnValueChanged;
        _observed = _loaded ? SettingsInternal as WeatherComponentSettings : null;
        if (_observed != null) _observed.PropertyChanged += OnValueChanged;
    }

    private void ObservePresenterLayout()
    {
        UnobservePresenterLayout();
        _presenter = FindComponentPresenter();
        if (_presenter == null)
        {
            return;
        }

        _presenterHeightCallback = _presenter.RegisterPropertyChangedCallback(
            HeightProperty, (_, _) => _root.InvalidateMeasure());
        _presenterVerticalAlignmentCallback = _presenter.RegisterPropertyChangedCallback(
            VerticalAlignmentProperty, (_, _) => _root.InvalidateMeasure());
    }

    private void UnobservePresenterLayout()
    {
        if (_presenter == null)
        {
            return;
        }

        _presenter.UnregisterPropertyChangedCallback(HeightProperty, _presenterHeightCallback);
        _presenter.UnregisterPropertyChangedCallback(VerticalAlignmentProperty, _presenterVerticalAlignmentCallback);
        _presenter = null;
        _presenterHeightCallback = 0;
        _presenterVerticalAlignmentCallback = 0;
    }

    private ComponentPresenter? FindComponentPresenter()
    {
        DependencyObject? current = this;
        while (current != null)
        {
            current = VisualTreeHelper.GetParent(current);
            if (current is ComponentPresenter presenter)
            {
                return presenter;
            }
        }

        return null;
    }

    private async void OnValueChanged(object? sender, PropertyChangedEventArgs args)
    {
        var generation = _generation;
        try
        {
            if (_dispatcher.HasThreadAccess) Render();
            else await _dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => { if (_loaded && generation == _generation) Render(); });
        }
        catch (Exception exception) { System.Diagnostics.Debug.WriteLine($"无法更新天气组件：{exception}"); }
    }

    private void Render()
    {
        if (SettingsInternal is not WeatherComponentSettings settings) return;
        SyncFontSize();
        var saved = _settingsService.Settings.LastWeatherInfo;
        var query = (_settingsService.Settings.WeatherLocation ?? new WeatherLocation()).Query;
        var reading = IsEditing ? WeatherPresentation.Sample : saved?.Location == query ? saved : null;
        var weather = reading?.Summary;
        var fresh = IsEditing || _weather.IsWeatherRefreshed;
        var summaryVisibility = Visible(settings.ShowSummary);
        _symbol.Visibility = summaryVisibility;
        _text.Visibility = summaryVisibility;
        var template = _weather.SelectedWeatherIconTemplate;
        var symbol = (settings.SummaryKind, weather?.Condition, weather?.WindDirection, weather?.AirQuality, template, ActualTheme);
        if (_shownIcon != symbol)
        {
            _symbol.Content = CreateSymbol(settings.SummaryKind, weather);
            SetIndependentForeground(_symbol, ForegroundProperty);
            _shownIcon = symbol;
        }

        _root.IsWindSummary = settings.SummaryKind == WeatherSummaryKind.Wind;
        _text.Text = (settings.SummaryKind switch
        {
            WeatherSummaryKind.Humidity => weather?.Humidity,
            WeatherSummaryKind.Wind => weather?.Wind,
            WeatherSummaryKind.AirQuality => weather?.AirQuality,
            WeatherSummaryKind.Pressure => weather?.Pressure,
            WeatherSummaryKind.FeelsLike => weather?.FeelsLike,
            _ => weather?.Temperature
        }) ?? "—";
        if (settings.SummaryKind == WeatherSummaryKind.Condition)
        {
            AutomationProperties.SetName(_text, $"{_weather.GetWeatherTextByCode(weather?.Condition)} {_text.Text}");
        }
        else
        {
            AutomationProperties.SetName(_text, _text.Text);
        }

        var alerts = settings.ShowAlerts && fresh ? reading?.Alerts ?? [] : [];
        if (_shownAlertMode != settings.AlertTextMode || !_shownAlerts.SequenceEqual(alerts))
        {
            _shownAlertMode = settings.AlertTextMode;
            _shownAlerts = alerts;
            _alerts.Children.Clear();
            foreach (var alert in alerts)
            {
                var badge = new WeatherAlertBadge(alert, settings.AlertTextMode, _metrics.Scale);
                SetIndependentForeground(badge, ForegroundProperty);
                _alerts.Children.Add(badge);
            }
        }
        _alerts.Visibility = Visible(alerts.Count > 0);

        var rainMinutes = reading?.RainMinutes ?? 0;
        _rain.Visibility = Visible(settings.ShowRainTime && fresh && rainMinutes != 0);
        _rainText.Text = WeatherPresentation.RainText(rainMinutes, settings.ApproximateLongRainTime);
        if (_rain.Visibility == Visibility.Visible)
        {
            var rainColor = WeatherVisuals.RainColor(this);
            if (_rainColor != rainColor || _rain.Background is not AcrylicBrush)
            {
                _rainColor = rainColor;
                _rain.BorderBrush = WeatherVisuals.RainBrush(this);
                _rain.Background = WeatherVisuals.RainAcrylicBrush(this);
            }
        }

        _updated.Visibility = Visible(settings.ShowSummary && weather != null && !fresh);
        _updated.Text = weather != null && !fresh ? WeatherPresentation.UpdateText(weather) : string.Empty;
        _root.InvalidateMeasure();
    }

    private void OnFontSizeChanged()
    {
        if (SyncFontSize())
        {
            _root.InvalidateMeasure();
        }
    }

    private void OnPresentationLayoutUpdated(object? sender, object args)
    {
        if (_presenter == null)
        {
            ObservePresenterLayout();
        }

        if (SyncFontSize())
        {
            _root.InvalidateMeasure();
        }

        if (ReferenceEquals(_lastForeground, Foreground)) return;
        _lastForeground = Foreground;
        SetIndependentForeground(_text, TextBlock.ForegroundProperty);
        SetIndependentForeground(_updated, TextBlock.ForegroundProperty);
        SetIndependentForeground(_rainText, TextBlock.ForegroundProperty);
        SetIndependentForeground(_rainIcon, TextBlock.ForegroundProperty);
        SetIndependentForeground(_symbol, ForegroundProperty);
        foreach (var badge in _alerts.Children) SetIndependentForeground(badge, ForegroundProperty);
    }

    private bool SyncFontSize()
    {
        var fontSize = FontSize;
        if (_appliedFontSize == fontSize)
        {
            return false;
        }

        _appliedFontSize = fontSize;
        _metrics = WeatherScaleMetrics.FromFontSize(fontSize);
        _root.Metrics = _metrics;
        _alerts.HorizontalSpacing = _metrics.AlertHorizontalSpacing;
        _alerts.VerticalSpacing = _metrics.AlertVerticalSpacing;
        _rain.Padding = new Thickness(_metrics.RainHorizontalPadding, 0, _metrics.RainHorizontalPadding, 0);
        _rain.CornerRadius = new CornerRadius(_metrics.PillCornerRadius);
        _rainContent.Spacing = _metrics.RainContentSpacing;
        _rainIcon.FontSize = _metrics.RainIconFontSize;
        _rainText.FontSize = _metrics.SecondaryFontSize;
        _updated.FontSize = _metrics.SecondaryFontSize;

        foreach (var child in _alerts.Children)
        {
            if (child is WeatherAlertBadge badge)
            {
                badge.SetScale(_metrics.Scale);
            }
        }

        return true;
    }

    private bool IsHeightConstrained(double availableHeight)
    {
        if (!double.IsFinite(availableHeight))
        {
            return false;
        }

        if (!double.IsNaN(Height))
        {
            return true;
        }

        var presenter = _presenter ?? FindComponentPresenter();
        if (presenter != null)
        {
            return !double.IsNaN(presenter.Height) || presenter.VerticalAlignment == VerticalAlignment.Stretch;
        }

        return VerticalAlignment == VerticalAlignment.Stretch;
    }

    // Hiding a badge or replacing an icon disconnects a shared acrylic brush even on labels that stay visible.
    private void SetIndependentForeground(DependencyObject target, DependencyProperty property)
    {
        if (Foreground is AcrylicBrush brush)
        {
            target.SetValue(property, BrushEditorOperations.Copy(brush));
        }
        else
        {
            target.ClearValue(property);
        }
    }

    private FrameworkElement CreateSymbol(WeatherSummaryKind kind, WeatherSummary? weather)
    {
        if (kind is WeatherSummaryKind.Condition) return WeatherVisuals.Pack(_weather, weather?.Condition, double.NaN, this);
        var icon = WeatherVisuals.Icon(kind switch
        {
            WeatherSummaryKind.Humidity => Icon.Drop,
            WeatherSummaryKind.Wind => Icon.WeatherBlowingSnow,
            WeatherSummaryKind.AirQuality => Icon.LeafTwo,
            WeatherSummaryKind.Pressure => Icon.Gauge,
            _ => Icon.Temperature
        }, WeatherScaleMetrics.DefaultSymbolSize, filled: kind != WeatherSummaryKind.Wind);
        if (kind == WeatherSummaryKind.AirQuality && WeatherVisuals.AqiBrush(this, weather?.AirQuality) is { } color)
        {
            icon.Foreground = color;
        }
        if (kind != WeatherSummaryKind.Wind)
        {
            return WrapSymbolInViewbox(icon);
        }
        var direction = WeatherVisuals.Icon(Icon.ArrowUp, WeatherScaleMetrics.DefaultSymbolSize, filled: true);
        direction.Margin = new Thickness(WeatherScaleMetrics.DefaultSummaryTextSpacing, 0, 0, 0);
        direction.RenderTransformOrigin = new Point(0.5, 0.5);
        if (double.TryParse(weather?.WindDirection, NumberStyles.Float, CultureInfo.InvariantCulture, out var angle) && double.IsFinite(angle))
        {
            direction.RenderTransform = new RotateTransform { Angle = (angle + 180) % 360 };
        }
        return WrapSymbolInViewbox(new StackPanel { Orientation = Orientation.Horizontal, Children = { icon, direction } });
    }

    private static Viewbox WrapSymbolInViewbox(UIElement child) => new()
    {
        Child = child,
        Stretch = Stretch.Uniform,
        VerticalAlignment = VerticalAlignment.Stretch
    };

    private static Visibility Visible(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    // Lays out weather sections horizontally while sizing the summary icon to the container height without mutating child DPs during Measure.
    private sealed class WeatherLayoutPanel : Panel
    {
        private readonly WeatherComponent _owner;
        private readonly FrameworkElement _symbol;
        private readonly FrameworkElement _text;
        private readonly FrameworkElement _alerts;
        private readonly FrameworkElement _rain;
        private readonly FrameworkElement _updated;

        public WeatherScaleMetrics Metrics { get; set; } = WeatherScaleMetrics.FromScale(1);
        public bool IsWindSummary { get; set; }

        public WeatherLayoutPanel(
            WeatherComponent owner,
            FrameworkElement symbol,
            FrameworkElement text,
            FrameworkElement alerts,
            FrameworkElement rain,
            FrameworkElement updated)
        {
            _owner = owner;
            _symbol = symbol;
            _text = text;
            _alerts = alerts;
            _rain = rain;
            _updated = updated;
            VerticalAlignment = VerticalAlignment.Stretch;
            Children.Add(symbol);
            Children.Add(text);
            Children.Add(alerts);
            Children.Add(rain);
            Children.Add(updated);
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            _owner.SyncFontSize();
            var metrics = Metrics;
            var measureHeight = availableSize.Height;
            var contentHeight = 0.0;

            MeasureIfVisible(_text, new Size(double.PositiveInfinity, measureHeight), ref contentHeight);
            MeasureIfVisible(_alerts, new Size(double.PositiveInfinity, measureHeight), ref contentHeight);
            MeasureIfVisible(_rain, new Size(double.PositiveInfinity, measureHeight), ref contentHeight);
            MeasureIfVisible(_updated, new Size(double.PositiveInfinity, measureHeight), ref contentHeight);

            var symbolHeight = 0.0;
            if (_symbol.Visibility == Visibility.Visible)
            {
                var targetHeight = WeatherScaleMetrics.ResolveSymbolHeight(
                    metrics.SymbolSize,
                    contentHeight,
                    availableSize.Height,
                    _owner.IsHeightConstrained(availableSize.Height));
                _symbol.Measure(new Size(double.PositiveInfinity, targetHeight));
                symbolHeight = _symbol.DesiredSize.Height;
            }

            return new Size(ComputeTotalWidth(metrics), Math.Max(symbolHeight, contentHeight));
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            var metrics = Metrics;
            var x = 0.0;
            var hasPreviousSection = false;

            var summaryHasSymbol = _symbol.Visibility == Visibility.Visible;
            var summaryHasText = _text.Visibility == Visibility.Visible;
            if (summaryHasSymbol || summaryHasText)
            {
                if (summaryHasSymbol)
                {
                    var width = _symbol.DesiredSize.Width;
                    _symbol.Arrange(new Rect(x, 0, width, finalSize.Height));
                    x += width;
                }

                if (summaryHasText)
                {
                    if (summaryHasSymbol && !IsWindSummary)
                    {
                        x += metrics.SummaryTextSpacing;
                    }

                    ArrangeCentered(_text, ref x, finalSize.Height);
                }

                hasPreviousSection = true;
            }

            ArrangeSection(_alerts, ref x, ref hasPreviousSection, metrics.RootSpacing, finalSize.Height);
            ArrangeSection(_rain, ref x, ref hasPreviousSection, metrics.RootSpacing, finalSize.Height);
            ArrangeSection(_updated, ref x, ref hasPreviousSection, metrics.RootSpacing, finalSize.Height);

            return finalSize;
        }

        private static void MeasureIfVisible(FrameworkElement element, Size available, ref double maxHeight)
        {
            if (element.Visibility != Visibility.Visible)
            {
                return;
            }

            element.Measure(available);
            maxHeight = Math.Max(maxHeight, element.DesiredSize.Height);
        }

        private double ComputeTotalWidth(WeatherScaleMetrics metrics)
        {
            var width = 0.0;
            var hasPreviousSection = false;

            var summaryHasSymbol = _symbol.Visibility == Visibility.Visible;
            var summaryHasText = _text.Visibility == Visibility.Visible;
            if (summaryHasSymbol || summaryHasText)
            {
                if (summaryHasSymbol)
                {
                    width += _symbol.DesiredSize.Width;
                }

                if (summaryHasText)
                {
                    if (summaryHasSymbol && !IsWindSummary)
                    {
                        width += metrics.SummaryTextSpacing;
                    }

                    width += _text.DesiredSize.Width;
                }

                hasPreviousSection = true;
            }

            AddSectionWidth(_alerts, ref width, ref hasPreviousSection, metrics.RootSpacing);
            AddSectionWidth(_rain, ref width, ref hasPreviousSection, metrics.RootSpacing);
            AddSectionWidth(_updated, ref width, ref hasPreviousSection, metrics.RootSpacing);
            return width;
        }

        private static void AddSectionWidth(FrameworkElement element, ref double width, ref bool hasPreviousSection, double spacing)
        {
            if (element.Visibility != Visibility.Visible)
            {
                return;
            }

            if (hasPreviousSection)
            {
                width += spacing;
            }

            width += element.DesiredSize.Width;
            hasPreviousSection = true;
        }

        private static void ArrangeSection(FrameworkElement element, ref double x, ref bool hasPreviousSection, double spacing, double finalHeight)
        {
            if (element.Visibility != Visibility.Visible)
            {
                return;
            }

            if (hasPreviousSection)
            {
                x += spacing;
            }

            ArrangeCentered(element, ref x, finalHeight);
            hasPreviousSection = true;
        }

        private static void ArrangeCentered(FrameworkElement element, ref double x, double finalHeight)
        {
            var size = element.DesiredSize;
            var y = (finalHeight - size.Height) / 2;
            element.Arrange(new Rect(x, y, size.Width, size.Height));
            x += size.Width;
        }
    }
}

public sealed class WeatherDefaultFeaturesProvider : IComponentDefaultFeaturesProvider
{
    public IEnumerable<FeatureInfo> CreateDefaultFeatures() => [TextDefaults.Size(WeatherScaleMetrics.DefaultFontSize)];
}
