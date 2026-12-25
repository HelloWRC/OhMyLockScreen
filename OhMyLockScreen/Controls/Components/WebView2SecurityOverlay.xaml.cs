using FluentIcons.Common;
using Microsoft.UI.Xaml.Controls;
using OhMyLockScreen.Helpers.UI;
using Windows.Foundation;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media.Animation;

namespace OhMyLockScreen.Controls.Components;

/// <summary>承载可交互 WebView2 顶部地址栏、输入警告横幅与首次交互警告遮罩的顶层覆盖控件。</summary>
public sealed partial class WebView2SecurityOverlay : UserControl
{
    private static readonly TimeSpan WarningFadeInDuration = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan WarningFadeOutDuration = TimeSpan.FromMilliseconds(150);

    private readonly Popup _popup;
    private Storyboard? _warningStoryboard;
    private bool _isInteractionWarningShown;
    private bool _isInputWarningShown;
    private bool _isClosed;

    public event EventHandler? Acknowledged;
    public event EventHandler? ExitLockScreenRequested;
    public event EventHandler? InputWarningClosed;

    public WebView2SecurityOverlay()
    {
        InitializeComponent();
        WarningIcon.IconSize = IconSize.Resizable;
        AddressGlobeIcon.IconSize = IconSize.Resizable;
        _popup = new Popup
        {
            Child = this,
            IsLightDismissEnabled = false
        };
    }

    internal void SetHost(string host)
    {
        AddressHostText.Text = host;
        WarningHostRun.Text = host;
    }

    internal void SetInteractionWarningVisible(bool visible, bool animate = true)
    {
        if (_isClosed)
        {
            return;
        }

        if (_isInteractionWarningShown == visible
            && (visible ? InteractionWarningLayer.Visibility == Visibility.Visible : InteractionWarningLayer.Visibility == Visibility.Collapsed))
        {
            return;
        }

        _isInteractionWarningShown = visible;
        StopWarningAnimation();

        if (!animate)
        {
            InteractionWarningLayer.Opacity = visible ? 1 : 0;
            InteractionWarningLayer.IsHitTestVisible = visible;
            InteractionWarningLayer.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            return;
        }

        if (visible)
        {
            InteractionWarningLayer.Visibility = Visibility.Visible;
            InteractionWarningLayer.IsHitTestVisible = true;
            StartWarningOpacityAnimation(InteractionWarningLayer.Opacity, 1, WarningFadeInDuration, hideOnComplete: false);
        }
        else
        {
            InteractionWarningLayer.IsHitTestVisible = false;
            StartWarningOpacityAnimation(InteractionWarningLayer.Opacity, 0, WarningFadeOutDuration, hideOnComplete: true);
        }
    }

    internal void SetInputWarningVisible(bool visible)
    {
        if (_isClosed)
        {
            return;
        }

        _isInputWarningShown = visible;
        InputWarningHost.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (visible && !InputWarningBar.IsOpen)
        {
            InputWarningBar.IsOpen = true;
        }
    }

    internal void UpdatePosition(FrameworkElement root, SecurityRect webBounds)
    {
        if (_isClosed)
        {
            return;
        }

        var viewportWidth = root.ActualWidth;
        var viewportHeight = root.ActualHeight;
        if (viewportWidth <= 0 || viewportHeight <= 0 || webBounds.IsEmpty)
        {
            HidePopup();
            return;
        }

        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362) && root.XamlRoot != null)
        {
            if (_popup.XamlRoot != root.XamlRoot)
            {
                _popup.XamlRoot = root.XamlRoot;
            }

            if (!ReferenceEquals(root.XamlRoot, Window.Current?.Content?.XamlRoot))
            {
                _popup.ShouldConstrainToRootBounds = true;
            }
        }

        Width = viewportWidth;
        Height = viewportHeight;
        OverlayCanvas.Width = viewportWidth;
        OverlayCanvas.Height = viewportHeight;

        if (!_popup.IsOpen)
        {
            _popup.IsOpen = true;
        }

        var addressBarHeight = MeasureHeight(AddressBar, Math.Min(Math.Max(webBounds.Width, WebView2SecurityOverlayLayout.MinAddressBarWidth), viewportWidth),
            WebView2SecurityOverlayLayout.DefaultAddressBarHeight);

        var inputBannerHeight = _isInputWarningShown
            ? MeasureHeight(InputWarningHost, Math.Min(Math.Max(webBounds.Width, WebView2SecurityOverlayLayout.MinInputBannerWidth), viewportWidth),
                WebView2SecurityOverlayLayout.DefaultInputBannerHeight)
            : 0;

        var warningMeasureWidth = Math.Min(Math.Max(webBounds.Width, WebView2SecurityOverlayLayout.MinWarningCardWidth), viewportWidth);
        WarningCard.Measure(new Size(warningMeasureWidth, viewportHeight));
        var warningCardWidth = Math.Max(WarningCard.DesiredSize.Width, WebView2SecurityOverlayLayout.MinWarningCardWidth);
        var warningCardHeight = WarningCard.DesiredSize.Height > 0
            ? WarningCard.DesiredSize.Height
            : WebView2SecurityOverlayLayout.DefaultWarningCardHeight;

        var layout = WebView2SecurityOverlayLayout.Compute(
            viewportWidth,
            viewportHeight,
            webBounds,
            addressBarHeight,
            _isInputWarningShown,
            inputBannerHeight,
            warningCardWidth,
            warningCardHeight);

        if (!layout.IsVisible)
        {
            HidePopup();
            return;
        }

        ApplyRect(AddressBar, layout.AddressBarBounds);

        if (_isInputWarningShown && !layout.InputBannerBounds.IsEmpty)
        {
            ApplyRect(InputWarningHost, layout.InputBannerBounds);
        }

        InteractionWarningLayer.Width = viewportWidth;
        InteractionWarningLayer.Height = viewportHeight;
        ApplyRect(WarningScrim, layout.WarningScrimBounds);
        ApplyRect(WarningCard, layout.WarningCardBounds);
    }

    internal void HidePopup()
    {
        if (_popup.IsOpen)
        {
            _popup.IsOpen = false;
        }
    }

    internal void Close()
    {
        if (_isClosed)
        {
            return;
        }

        _isClosed = true;
        StopWarningAnimation();
        _isInteractionWarningShown = false;
        _isInputWarningShown = false;
        InteractionWarningLayer.Visibility = Visibility.Collapsed;
        InteractionWarningLayer.Opacity = 0;
        InteractionWarningLayer.IsHitTestVisible = false;
        InputWarningHost.Visibility = Visibility.Collapsed;
        HidePopup();
        _popup.Child = null;
    }

    private static double MeasureHeight(FrameworkElement element, double availableWidth, double fallbackHeight)
    {
        if (element.ActualHeight > 0 && Math.Abs(element.ActualWidth - availableWidth) < 1)
        {
            return element.ActualHeight;
        }

        element.Measure(new Size(Math.Max(availableWidth, 1), double.PositiveInfinity));
        return element.DesiredSize.Height > 0 ? element.DesiredSize.Height : fallbackHeight;
    }

    private static void ApplyRect(FrameworkElement element, SecurityRect rect)
    {
        Canvas.SetLeft(element, rect.Left);
        Canvas.SetTop(element, rect.Top);
        element.Width = Math.Max(0, rect.Width);
        element.Height = Math.Max(0, rect.Height);
    }

    private void StartWarningOpacityAnimation(double from, double to, TimeSpan duration, bool hideOnComplete)
    {
        var storyboard = new Storyboard();
        var animation = new DoubleAnimationUsingKeyFrames
        {
            Duration = new Duration(duration),
            FillBehavior = FillBehavior.HoldEnd
        };
        animation.KeyFrames.Add(new DiscreteDoubleKeyFrame
        {
            KeyTime = KeyTime.FromTimeSpan(TimeSpan.Zero),
            Value = from
        });
        animation.KeyFrames.Add(new SplineDoubleKeyFrame
        {
            KeyTime = KeyTime.FromTimeSpan(duration),
            Value = to,
            KeySpline = new KeySpline
            {
                ControlPoint1 = new Point(0.1, 0.9),
                ControlPoint2 = new Point(0.2, 1)
            }
        });

        Storyboard.SetTarget(animation, InteractionWarningLayer);
        Storyboard.SetTargetProperty(animation, nameof(UIElement.Opacity));
        storyboard.Children.Add(animation);
        storyboard.Completed += (_, _) =>
        {
            if (ReferenceEquals(_warningStoryboard, storyboard))
            {
                _warningStoryboard = null;
                InteractionWarningLayer.Opacity = to;
                if (hideOnComplete && !_isInteractionWarningShown)
                {
                    InteractionWarningLayer.Visibility = Visibility.Collapsed;
                }
            }
        };

        _warningStoryboard = storyboard;
        storyboard.Begin();
    }

    private void StopWarningAnimation()
    {
        if (_warningStoryboard is { } storyboard)
        {
            _warningStoryboard = null;
            storyboard.Stop();
        }
    }

    private void OnAcknowledgeClick(object sender, RoutedEventArgs e)
    {
        Acknowledged?.Invoke(this, EventArgs.Empty);
    }

    private void OnExitLockScreenClick(object sender, RoutedEventArgs e)
    {
        ExitLockScreenRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnInputWarningCloseButtonClick(InfoBar sender, object args)
    {
        InputWarningClosed?.Invoke(this, EventArgs.Empty);
    }

    private void OnInputWarningClosing(InfoBar sender, InfoBarClosingEventArgs args)
    {
        // InfoBar 默认关闭会直接折叠内部状态；由外部安全状态机统一控制显隐以便后续复用。
        args.Cancel = true;
    }

    private void OnBlockingSurfacePointerPressed(object sender, PointerRoutedEventArgs e)
    {
        e.Handled = true;
    }
}
