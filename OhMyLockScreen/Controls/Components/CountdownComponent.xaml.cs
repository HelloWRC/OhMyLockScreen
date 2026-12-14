using System.ComponentModel;
using OhMyLockScreen.Models.Scene;
using OhMyLockScreen.Shared.Abstractions.Controls;
using OhMyLockScreen.Shared.Attributes.Scene;
using OhMyLockScreen.Shared.Helpers.UI;
using Windows.Foundation;
using Windows.UI.Text;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace OhMyLockScreen.Controls.Components;

[ComponentInfo(Id, "倒计时", FluentIcons.Common.Icon.Timer, "显示距离指定时刻、周期结束或自然日、周结束的剩余时间。")]
[ComponentDefaultFeatures(typeof(CountdownDefaultFeaturesProvider))]
public sealed partial class CountdownComponent : CountdownComponentBase, ITextStyleTarget
{
    public const string Id = "omls.components.countdown";

    private readonly TimeProvider _timeProvider;
    private readonly DispatcherTimer _timer = new();
    private CountdownComponentSettings? _observed;
    private AcrylicBrush? _inheritedAcrylic;

    public FrameworkElement TextElement => InheritedText;
    public string DisplayText { get; private set; } = "";
    public double Progress { get; private set; }
    public double RingSize { get; private set; }
    public Brush? ResolvedAccent { get; private set; }

    public CountdownComponent(TimeProvider timeProvider)
    {
        _timeProvider = timeProvider;
        InitializeComponent();
        _timer.Tick += OnTick;
    }

    protected override void OnSettingsChanged()
    {
        Bindings.Update();
        ObserveSettings(IsLoaded);
        RefreshSettings();
    }

    protected override void OnBlobUriConverterChanged() => ResolveAccent();
    protected override void OnThemeAccentChanged() => ResolveAccent();

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        LayoutUpdated -= OnForegroundLayoutUpdated;
        LayoutUpdated += OnForegroundLayoutUpdated;
        ObserveSettings(true);
        RefreshSettings();
        _timer.Start();
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        if (IsLoaded)
        {
            return;
        }

        _timer.Stop();
        LayoutUpdated -= OnForegroundLayoutUpdated;
        _inheritedAcrylic = null;
        ObserveSettings(false);
    }

    private void ObserveSettings(bool loaded)
    {
        if (_observed != null)
        {
            _observed.PropertyChanged -= OnSettingChanged;
        }

        _observed = loaded ? Settings : null;
        if (_observed != null)
        {
            _observed.PropertyChanged += OnSettingChanged;
        }
    }

    private void OnSettingChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(Settings.AccentBrush))
        {
            ResolveAccent();
        }
        else if (args.PropertyName is nameof(Settings.EmphasizeEventName) or nameof(Settings.EmphasizeCountdown)
            or nameof(Settings.EmphasizeConnectors))
        {
            UpdateTextAccent();
        }

        if (args.PropertyName is nameof(Settings.CustomizeEventNameText) or nameof(Settings.EventNameFontSize)
            or nameof(Settings.IsEventNameBold)
            or nameof(Settings.CustomizeCountdownText) or nameof(Settings.EffectiveCountdownFontSize)
            or nameof(Settings.IsCountdownBold)
            or nameof(Settings.CustomizeConnectorsText) or nameof(Settings.ConnectorsFontSize)
            or nameof(Settings.IsConnectorsBold))
        {
            UpdateTextStyles();
        }

        if (args.PropertyName == nameof(Settings.Format))
        {
            UpdateInterval();
        }

        Refresh();
    }

    private void RefreshSettings()
    {
        ResolveAccent();
        UpdateTextStyles();
        UpdateInterval();
        Refresh();
    }

    private void UpdateTextStyles()
    {
        ApplyTextStyle(EventText, Settings.CustomizeEventNameText,
            Settings.EventNameFontSize is >= 1 and <= 512 ? Settings.EventNameFontSize : 16,
            Settings.IsEventNameBold);
        ApplyTextStyle(ValueText, Settings.CustomizeCountdownText,
            Settings.EffectiveCountdownFontSize,
            Settings.IsCountdownBold);
        var connectorsFontSize = Settings.ConnectorsFontSize is >= 1 and <= 512 ? Settings.ConnectorsFontSize : 16;
        ApplyTextStyle(Prefix, Settings.CustomizeConnectorsText, connectorsFontSize, Settings.IsConnectorsBold);
        ApplyTextStyle(ConnectorText, Settings.CustomizeConnectorsText, connectorsFontSize, Settings.IsConnectorsBold);

        static void ApplyTextStyle(TextBlock target, bool customize, double fontSize, bool bold)
        {
            if (customize)
            {
                target.FontSize = fontSize;
                target.FontWeight = bold ? FontWeights.Bold : FontWeights.Normal;
                target.FontStyle = FontStyle.Normal;
                target.CharacterSpacing = 0;
            }
            else
            {
                target.ClearValue(TextBlock.FontSizeProperty);
                target.ClearValue(TextBlock.FontWeightProperty);
                target.ClearValue(TextBlock.FontStyleProperty);
                target.ClearValue(TextBlock.CharacterSpacingProperty);
            }
        }
    }

    private void ResolveAccent()
    {
        // x:Bind 在函数实参变为 null 时跳过更新，清除画刷时直接发布主题值。
        if (SettingsInternal is not CountdownComponentSettings settings)
        {
            return;
        }

        var brush = SceneImageBrush.Resolve(settings.AccentBrush, BlobUriConverter) ?? ThemeAccent;
        if (!ReferenceEquals(ResolvedAccent, brush))
        {
            ResolvedAccent = brush;
            OnPropertyChanged(nameof(ResolvedAccent));
        }

        UpdateTextAccent();
    }

    private void OnForegroundLayoutUpdated(object? sender, object args)
    {
        // 父级前景可能在 Loaded 后才完成继承，且不触发属性变更通知。
        if (!ReferenceEquals(_inheritedAcrylic, Foreground as AcrylicBrush))
        {
            UpdateTextAccent();
        }
    }

    private void UpdateTextAccent()
    {
        _inheritedAcrylic = Foreground as AcrylicBrush;
        SetForeground(EventText, Settings.EmphasizeEventName ? ResolvedAccent : _inheritedAcrylic);
        SetForeground(ValueText, Settings.EmphasizeCountdown ? ResolvedAccent : _inheritedAcrylic);
        var connectors = Settings.EmphasizeConnectors ? ResolvedAccent : _inheritedAcrylic;
        SetForeground(Prefix, connectors);
        SetForeground(ConnectorText, connectors);

        static void SetForeground(TextBlock target, Brush? brush)
        {
            if (brush != null)
            {
                // 各段文字独立持有亚克力连接，避免其他元素卸载或折叠时断开共享画刷。
                target.Foreground = brush is AcrylicBrush ? BrushEditorOperations.Copy(brush) : brush;
            }
            else
            {
                target.ClearValue(TextBlock.ForegroundProperty);
            }
        }
    }

    private void UpdateInterval()
    {
        var format = Settings.Format ?? "";
        _timer.Interval = TimeSpan.FromMilliseconds(format.Contains("%x", StringComparison.OrdinalIgnoreCase) ? 33 : 1000);
    }

    private void OnTick(object? sender, object args) => Refresh();

    private void Refresh()
    {
        var value = CountdownValue.Calculate(Settings, _timeProvider.GetLocalNow().DateTime);
        var text = value.Format(Settings.Format ?? "");
        var progress = (Settings.InvertProgress ? value.RemainingRatio : value.ElapsedRatio) * 100;
        if (DisplayText != text)
        {
            DisplayText = text;
            OnPropertyChanged(nameof(DisplayText));
        }

        if (Progress != progress)
        {
            Progress = progress;
            OnPropertyChanged(nameof(Progress));
        }
    }

    private void OnContentSizeChanged(object sender, SizeChangedEventArgs args)
    {
        var height = ((FrameworkElement)sender).ActualHeight;
        if (RingSize != height)
        {
            RingSize = height;
            OnPropertyChanged(nameof(RingSize));
        }
    }

    private Visibility BarVisibility(CountdownProgressMode mode) =>
        mode == CountdownProgressMode.Bar ? Visibility.Visible : Visibility.Collapsed;

    private Visibility RingVisibility(CountdownProgressMode mode) =>
        mode == CountdownProgressMode.Ring ? Visibility.Visible : Visibility.Collapsed;

    private Visibility ConnectorVisibility(bool compact) => compact ? Visibility.Collapsed : Visibility.Visible;
    private Orientation Direction(bool multiline) => multiline ? Orientation.Vertical : Orientation.Horizontal;
    private int BarRow(bool multiline) => multiline ? 1 : 0;
    private int BarColumn(bool multiline) => multiline ? 0 : 1;
    private int BarColumnSpan(bool multiline) => multiline ? 2 : 1;
    private Thickness BarMargin(bool multiline) => multiline ? new Thickness(0, 6, 0, 0) : new Thickness(8, 0, 0, 0);
    private double BarHeight(bool multiline) => multiline ? 8 : 32;
    private Visibility SingleLineVisibility(bool multiline) => multiline ? Visibility.Collapsed : Visibility.Visible;
    private double TextSpacing(bool multiline, CountdownProgressMode mode) =>
        multiline && mode == CountdownProgressMode.Bar ? 6 : 4;

    // 这些属性由「文本」特性直接设置在 InheritedText 上，无法像字号和字重一样原生继承。
    private double PartLineHeight(bool customize, double height) => customize ? 0 : height;
    private LineStackingStrategy PartLineStrategy(bool customize, LineStackingStrategy strategy) =>
        customize ? LineStackingStrategy.MaxHeight : strategy;
    private TextAlignment PartAlignment(bool customize, TextAlignment alignment) => customize ? TextAlignment.Left : alignment;
    private TextDecorations PartDecorations(bool customize, TextDecorations decorations) => customize ? TextDecorations.None : decorations;

    private Brush? ProgressBrush(Brush? theme, Brush? accent, bool enabled) =>
        enabled ? accent : theme;

    private Visibility CustomRingVisibility(Brush? brush, bool enabled) =>
        enabled && brush is not null and not SolidColorBrush ? Visibility.Visible : Visibility.Collapsed;

    private Visibility NativeRingVisibility(Brush? brush, bool enabled) =>
        CustomRingVisibility(brush, enabled) == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;

    private Visibility ShowArc(double progress) => progress is > 0 and < 100 ? Visibility.Visible : Visibility.Collapsed;
    private Visibility IsFull(double progress) => progress >= 100 ? Visibility.Visible : Visibility.Collapsed;
    private bool IsLargeArc(double progress) => progress > 50;

    private Point ArcEnd(double progress)
    {
        var angle = progress * Math.Tau / 100;
        return new Point(50 + 46 * Math.Sin(angle), 50 - 46 * Math.Cos(angle));
    }
}
