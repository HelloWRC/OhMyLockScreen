using System.Globalization;
using OhMyLockScreen.Services.Diagnostics;
using OhMyLockScreen.Services.Display;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace OhMyLockScreen.Controls.UI;

/// <summary>
/// 调试期右下角帧率与帧时间抖动指示器（参考 osu! 双胶囊 + 左侧 10 格抖动条与 Fluent 2 亚克力）。
/// 捕获与刷新由 <see cref="IsActive"/> 与 <see cref="CaptureTarget"/> 驱动，WGC 不可用时自动隐藏。
/// </summary>
public sealed partial class FrameRateIndicator : UserControl
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan StableDuration = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan JitterDecayStep = TimeSpan.FromMilliseconds(800);
    private static readonly TimeSpan JitterFadeDelayPerIndex = TimeSpan.FromMilliseconds(320);

    public static readonly DependencyProperty IsActiveProperty = DependencyProperty.Register(
        nameof(IsActive),
        typeof(bool),
        typeof(FrameRateIndicator),
        new PropertyMetadata(false, OnIsActiveChanged));

    public static readonly DependencyProperty CaptureTargetProperty = DependencyProperty.Register(
        nameof(CaptureTarget),
        typeof(UIElement),
        typeof(FrameRateIndicator),
        new PropertyMetadata(null, OnCaptureTargetChanged));

    private readonly FrameRateMetricsCalculator _calculator;
    private readonly Border[] _jitterBlocks;
    private readonly TimeSpan[] _jitterFadeAt;
    private readonly Brush? _idleBackgroundBrush;
    private readonly Brush? _smoothBackgroundBrush;
    private readonly Brush? _moderateBackgroundBrush;
    private readonly Brush? _poorBackgroundBrush;
    private readonly Brush? _darkPillTextBrush;
    private readonly Brush? _darkPillUnitTextBrush;
    private readonly Brush? _lightPillTextBrush;
    private readonly Brush? _lightPillUnitTextBrush;
    private readonly Brush? _idlePillTextBrush;
    private readonly Brush? _idlePillUnitTextBrush;
    private readonly Brush? _brightPillBorderBrush;
    private readonly Brush? _darkPillBorderBrush;

    private DispatcherTimer? _refreshTimer;
    private WgcFrameRateSampler? _sampler;
    private UIElement? _activeTarget;
    private bool _isLoaded;
    private bool _isUnavailable;
    private TimeSpan _nextDisplayCheck;
    private double _refreshRate;
    private TimeSpan? _stableSince;
    private TimeSpan _lastSnapshotTime;
    private bool _showTimeOnly;

    private int _lastDisplayedFps = int.MinValue;
    private int _lastDisplayedFrameTimeTenths = int.MinValue;
    private FrameRateSmoothness? _lastFpsSmoothness;
    private FrameRateSmoothness? _lastFrameTimeSmoothness;
    private int _visibleJitterBlocks;

    public FrameRateIndicator()
        : this(new FrameRateMetricsCalculator())
    {
    }

    internal FrameRateIndicator(FrameRateMetricsCalculator calculator)
    {
        _calculator = calculator;
        InitializeComponent();

        // 索引 0 为最右侧紧贴 ms 胶囊的黄格，向左递增至索引 9 红格。
        _jitterBlocks =
        [
            JitterBlock0,
            JitterBlock1,
            JitterBlock2,
            JitterBlock3,
            JitterBlock4,
            JitterBlock5,
            JitterBlock6,
            JitterBlock7,
            JitterBlock8,
            JitterBlock9
        ];
        _jitterFadeAt = new TimeSpan[_jitterBlocks.Length];

        _idleBackgroundBrush = TryGetBrush("IdleBackgroundBrush");
        _smoothBackgroundBrush = TryGetBrush("SmoothBackgroundBrush");
        _moderateBackgroundBrush = TryGetBrush("ModerateBackgroundBrush");
        _poorBackgroundBrush = TryGetBrush("PoorBackgroundBrush");

        _darkPillTextBrush = TryGetBrush("DarkPillTextBrush");
        _darkPillUnitTextBrush = TryGetBrush("DarkPillUnitTextBrush");
        _lightPillTextBrush = TryGetBrush("LightPillTextBrush");
        _lightPillUnitTextBrush = TryGetBrush("LightPillUnitTextBrush");
        _idlePillTextBrush = TryGetBrush("IdlePillTextBrush");
        _idlePillUnitTextBrush = TryGetBrush("IdlePillUnitTextBrush");

        _brightPillBorderBrush = TryGetBrush("BrightPillBorderBrush");
        _darkPillBorderBrush = TryGetBrush("DarkPillBorderBrush");

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public bool IsActive
    {
        get => GetValue(IsActiveProperty) is true;
        set => SetValue(IsActiveProperty, value);
    }

    public UIElement? CaptureTarget
    {
        get => (UIElement?)GetValue(CaptureTargetProperty);
        set => SetValue(CaptureTargetProperty, value);
    }

    internal FrameRateMetricsCalculator Calculator => _calculator;

    // XAML 岛与同线程的 CoreWindow 可能位于不同的显示器。
    internal nint HostWindow { get; set; }

    private static void OnIsActiveChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is FrameRateIndicator indicator)
        {
            if (e.NewValue is false)
            {
                indicator._isUnavailable = false;
            }

            indicator.UpdateCaptureState();
        }
    }

    private static void OnCaptureTargetChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is FrameRateIndicator indicator)
        {
            indicator._isUnavailable = false;
            indicator.UpdateCaptureState();
        }
    }

    private Brush? TryGetBrush(string key) =>
        Resources.TryGetValue(key, out object? value) ? value as Brush : null;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_isLoaded)
        {
            return;
        }

        _isLoaded = true;
        _isUnavailable = false;
        UpdateCaptureState();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (IsLoaded)
        {
            return;
        }

        _isLoaded = false;
        StopCaptureAndHide();
    }

    private void UpdateCaptureState()
    {
        var target = CaptureTarget;
        bool isAttached = _isLoaded || IsLoaded;
        if (!isAttached || !IsActive || target is null || _isUnavailable)
        {
            StopCaptureAndHide();
            return;
        }

        _isLoaded = true;

        if (_sampler is not null && ReferenceEquals(_activeTarget, target) && !_sampler.IsUnavailable)
        {
            Opacity = 1;
            EnsureTimerRunning();
            return;
        }

        StopCaptureCore();
        ApplySnapshot(FrameRateSnapshot.Idle);

        var sampler = new WgcFrameRateSampler(_calculator);
        sampler.Unavailable += OnSamplerUnavailable;

        if (!sampler.TryStart(target))
        {
            sampler.Unavailable -= OnSamplerUnavailable;
            sampler.Dispose();
            _isUnavailable = true;
            Opacity = 0;
            return;
        }

        _sampler = sampler;
        _activeTarget = target;
        Opacity = 1;
        EnsureTimerRunning();
    }

    private void EnsureTimerRunning()
    {
        if (_refreshTimer is null)
        {
            _refreshTimer = new DispatcherTimer { Interval = RefreshInterval };
            _refreshTimer.Tick += OnRefreshTimerTick;
        }

        if (!_refreshTimer.IsEnabled)
        {
            _refreshTimer.Start();
        }
    }

    private void OnRefreshTimerTick(object? sender, object e)
    {
        if (!_isLoaded || !IsActive || _sampler is null)
        {
            StopCaptureAndHide();
            return;
        }

        if (_sampler.IsUnavailable)
        {
            HandleUnavailable();
            return;
        }

        var now = _calculator.Now;
        if (now >= _nextDisplayCheck)
        {
            _nextDisplayCheck = now + TimeSpan.FromSeconds(1);
            double refreshRate = DisplayTopologyNative.GetWindowRefreshRate(HostWindow);
            if (refreshRate != _refreshRate)
            {
                _refreshRate = refreshRate;
                _stableSince = null;
                _showTimeOnly = false;
            }
        }

        ApplySnapshot(_calculator.GetSnapshot());
    }

    private void OnSamplerUnavailable(object? sender, EventArgs e)
    {
        if (!ReferenceEquals(sender, _sampler))
        {
            return;
        }

        HandleUnavailable();
    }

    private void HandleUnavailable()
    {
        _isUnavailable = true;
        StopCaptureAndHide();
    }

    private void StopCaptureAndHide()
    {
        StopCaptureCore();
        Opacity = 0;
    }

    private void StopCaptureCore()
    {
        if (_refreshTimer is not null)
        {
            _refreshTimer.Stop();
            _refreshTimer.Tick -= OnRefreshTimerTick;
            _refreshTimer = null;
        }

        if (_sampler is not null)
        {
            var sampler = _sampler;
            _sampler = null;
            sampler.Unavailable -= OnSamplerUnavailable;
            sampler.Dispose();
        }

        _activeTarget = null;
        _nextDisplayCheck = TimeSpan.Zero;
        _stableSince = null;
        _showTimeOnly = false;
        Array.Clear(_jitterFadeAt);
        while (_visibleJitterBlocks > 0)
        {
            _jitterBlocks[--_visibleJitterBlocks].Opacity = 0;
        }

        _calculator.Reset();
    }

    private void UpdateStableState(FrameRateSnapshot snapshot)
    {
        var now = _calculator.Now;
        // 收起条件比重新显示更严格，避免临界点的小幅波动反复触发动画。
        double minimumFps = _refreshRate * (_showTimeOnly ? 0.95 : 0.97);
        double maximumJitter = _showTimeOnly ? 2.8 : 1.8;
        if (_refreshRate <= 0 || snapshot.Fps < minimumFps || snapshot.JitterMs >= maximumJitter
            || now - _lastSnapshotTime >= FrameRateMetricsCalculator.IdleTimeout)
        {
            _stableSince = null;
            _showTimeOnly = false;
        }
        else
        {
            _stableSince ??= now;
            _showTimeOnly = now - _stableSince.Value >= StableDuration;
        }

        _lastSnapshotTime = now;
        FpsPillBorder.Opacity = _showTimeOnly ? 0 : 1;
    }

    internal void ApplySnapshot(FrameRateSnapshot snapshot)
    {
        UpdateStableState(snapshot);
        bool isFpsIdle = snapshot.Smoothness == FrameRateSmoothness.Idle;
        int displayedFps = isFpsIdle ? 0 : Math.Max(1, (int)Math.Round(snapshot.Fps));
        if (displayedFps != _lastDisplayedFps)
        {
            _lastDisplayedFps = displayedFps;
            FpsValueTextBlock.Text = isFpsIdle
                ? "0"
                : displayedFps.ToString(CultureInfo.InvariantCulture);
        }

        bool isFrameTimeIdle = snapshot.FrameTimeSmoothness == FrameRateSmoothness.Idle;
        int displayedFrameTimeTenths = isFrameTimeIdle ? -1 : Math.Max(0, (int)Math.Round(snapshot.FrameTimeMs * 10d));
        if (displayedFrameTimeTenths != _lastDisplayedFrameTimeTenths)
        {
            _lastDisplayedFrameTimeTenths = displayedFrameTimeTenths;
            FrameTimeTextBlock.Text = isFrameTimeIdle
                ? "--ms"
                : string.Create(CultureInfo.InvariantCulture, $"{displayedFrameTimeTenths / 10d:0.0}ms");
        }

        if (_lastFpsSmoothness != snapshot.Smoothness)
        {
            _lastFpsSmoothness = snapshot.Smoothness;
            ApplyPillStyle(FpsPillBorder, FpsValueTextBlock, FpsUnitTextBlock, snapshot.Smoothness);
        }

        if (_lastFrameTimeSmoothness != snapshot.FrameTimeSmoothness)
        {
            _lastFrameTimeSmoothness = snapshot.FrameTimeSmoothness;
            ApplyPillStyle(FrameTimePillBorder, FrameTimeTextBlock, unitText: null, snapshot.FrameTimeSmoothness);
        }

        int targetLevel = _showTimeOnly || (isFpsIdle && isFrameTimeIdle)
            ? 0
            : Math.Clamp(snapshot.JitterLevel, 0, _jitterBlocks.Length);
        UpdateJitterBlocks(targetLevel, _lastSnapshotTime);
    }

    private void UpdateJitterBlocks(int targetLevel, TimeSpan now)
    {
        // g0v0 每 800 ms 减一格，索引 i 额外延迟 i × 320 ms 才淡出。
        for (int i = 0; i < targetLevel; i++)
        {
            var fadeAt = now + JitterDecayStep * (targetLevel - i) + JitterFadeDelayPerIndex * i;
            if (fadeAt > _jitterFadeAt[i])
            {
                _jitterFadeAt[i] = fadeAt;
            }
        }

        while (_visibleJitterBlocks < targetLevel)
        {
            _jitterBlocks[_visibleJitterBlocks++].Opacity = 1;
        }

        // 即使 UI 线程错过多次刷新，每次也只熄灭最左侧一格。
        if (_visibleJitterBlocks > targetLevel && now >= _jitterFadeAt[_visibleJitterBlocks - 1])
        {
            _jitterBlocks[--_visibleJitterBlocks].Opacity = 0;
        }
    }

    private void ApplyPillStyle(
        Border pillBorder,
        TextBlock primaryText,
        TextBlock? unitText,
        FrameRateSmoothness smoothness)
    {
        (Brush? background, Brush? textBrush, Brush? unitBrush, Brush? borderBrush) = smoothness switch
        {
            FrameRateSmoothness.Smooth =>
                (_smoothBackgroundBrush, _darkPillTextBrush, _darkPillUnitTextBrush, _brightPillBorderBrush),
            FrameRateSmoothness.Moderate =>
                (_moderateBackgroundBrush, _darkPillTextBrush, _darkPillUnitTextBrush, _brightPillBorderBrush),
            FrameRateSmoothness.Poor =>
                (_poorBackgroundBrush, _lightPillTextBrush, _lightPillUnitTextBrush, _darkPillBorderBrush),
            _ =>
                (_idleBackgroundBrush, _idlePillTextBrush, _idlePillUnitTextBrush, _darkPillBorderBrush)
        };

        if (background is not null)
        {
            pillBorder.Background = background;
        }

        if (borderBrush is not null)
        {
            pillBorder.BorderBrush = borderBrush;
        }

        if (textBrush is not null)
        {
            primaryText.Foreground = textBrush;
        }

        if (unitText is not null && unitBrush is not null)
        {
            unitText.Foreground = unitBrush;
        }
    }
}
