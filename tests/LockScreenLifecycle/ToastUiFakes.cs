// The production host, API, collection and lifetime run against these declarations.
// Native pointer handling, acrylic resources and animation are verified by the UWP build.
using OhMyLockScreen.Shared.Helpers.UI;
using OhMyLockScreen.Shared.Models.UI;

namespace Microsoft.UI.Xaml.Controls
{
    public enum InfoBarSeverity { Informational, Success, Warning, Error }

    public static class BackdropMaterial
    {
        public static readonly Windows.UI.Xaml.DependencyProperty ApplyToRootOrPageBackgroundProperty =
            Windows.UI.Xaml.DependencyProperty.RegisterAttached(
                "ApplyToRootOrPageBackground",
                typeof(bool),
                typeof(BackdropMaterial),
                new Windows.UI.Xaml.PropertyMetadata(false));

        public static bool GetApplyToRootOrPageBackground(Windows.UI.Xaml.Controls.Control element) =>
            (bool)(element.GetValue(ApplyToRootOrPageBackgroundProperty) ?? false);

        public static void SetApplyToRootOrPageBackground(Windows.UI.Xaml.Controls.Control element, bool value)
        {
            var previous = GetApplyToRootOrPageBackground(element);
            element.SetValue(ApplyToRootOrPageBackgroundProperty, value);
            if (!value && previous)
            {
                element.ClearValue(Windows.UI.Xaml.Controls.Control.BackgroundProperty);
            }
        }
    }

    public sealed class ProgressRing : Windows.UI.Xaml.Controls.Control
    {
        public bool IsActive { get; set; } = true;
    }
}

namespace Windows.UI.Xaml.Controls.Primitives
{
    public class ButtonBase : Windows.UI.Xaml.Controls.Control
    {
        public bool IsEnabled { get; set; } = true;
        public event Windows.UwpEventHandler<Windows.UI.Xaml.RoutedEventArgs>? Click;
        public void RaiseClick() => Click?.Invoke(this, new());
    }
}

namespace Windows.UI.Core
{
    public sealed class CoreWindowEventArgs : EventArgs;
}

namespace Windows.ApplicationModel.Core
{
    public sealed class CoreApplicationView
    {
        public CoreApplicationViewTitleBar TitleBar { get; } = new();
    }

    public sealed class CoreApplicationViewTitleBar
    {
        public bool ExtendViewIntoTitleBar { get; set; }
        public bool IsVisible { get; set; } = true;
        public double Height { get; set; } = 32;
    }
}

namespace Windows.UI.Xaml.Navigation
{
    public enum NavigationMode
    {
        New,
        Back,
        Forward,
        Refresh
    }

    public sealed class NavigationEventArgs : EventArgs
    {
        public NavigationEventArgs()
            : this(NavigationMode.New, null)
        {
        }

        public NavigationEventArgs(NavigationMode navigationMode, object? parameter)
        {
            NavigationMode = navigationMode;
            Parameter = parameter;
        }

        public NavigationMode NavigationMode { get; }
        public object? Parameter { get; }
    }
}

namespace Windows.UI.Xaml
{
    public enum ElementTheme { Default, Light, Dark }
    public sealed class XamlRoot
    {
        public UIElement? Content { get; set; }
    }
}

namespace Windows.UI.Xaml.Media
{
    public sealed class GeneralTransform
    {
        public Windows.Foundation.Point TransformPoint(Windows.Foundation.Point point) => point;
    }

    public static class VisualTreeHelper
    {
        public static Windows.UI.Xaml.DependencyObject? GetParent(Windows.UI.Xaml.DependencyObject element)
        {
            if (element.VisualParent != null) return element.VisualParent;
            if (Windows.UI.Xaml.Window.Current.Content is Windows.UI.Xaml.Controls.Panel panel &&
                element is Windows.UI.Xaml.UIElement child && panel.Children.Contains(child)) return panel;
            return null;
        }
    }
}

namespace Windows.UI.Xaml.Controls
{
    public enum ScrollMode { Disabled, Auto }
    public enum ScrollBarVisibility { Disabled, Auto }

    public class Button : Windows.UI.Xaml.Controls.Primitives.ButtonBase
    {
        public object? Content { get; set; }
    }

    public sealed class ScrollViewer : Control
    {
        public object? Content { get; set; }
        public ScrollMode HorizontalScrollMode { get; set; }
        public ScrollMode VerticalScrollMode { get; set; }
        public ScrollBarVisibility HorizontalScrollBarVisibility { get; set; }
        public ScrollBarVisibility VerticalScrollBarVisibility { get; set; }
        public bool IsTabStop { get; set; }
        public bool ChangeView(double? horizontal, double? vertical, float? zoom, bool disableAnimation) => true;
    }
}

namespace OhMyLockScreen.Shared.Controls.UI
{
    internal sealed class ToastCard : Windows.UI.Xaml.Controls.Grid, IDisposable
    {
        private readonly ToastLifetime _lifetime;
        internal ToastMessage Message { get; }
        internal event EventHandler? Removed;
        internal bool Disposed { get; private set; }

        internal ToastCard(ToastMessage message, AppToastAdorner adorner)
        {
            Message = message;
            _lifetime = new ToastLifetime(message, TimeProvider.System, action => action());
            message.Closed += OnClosed;
        }

        private void OnClosed(object? sender, EventArgs args) => Removed?.Invoke(this, EventArgs.Empty);

        public void Dispose()
        {
            Disposed = true;
            _lifetime.Dispose();
            Message.Closed -= OnClosed;
        }
    }
}

namespace OhMyLockScreen.Controls.UI
{
    public sealed partial class UnhandledExceptionToastContent
    {
        private void InitializeComponent()
        {
        }
    }

    public sealed partial class LockScreenLoadingOverlay
    {
        internal Windows.UI.Xaml.Controls.Grid OverlayRoot { get; } = new()
        {
            Opacity = 0,
            IsHitTestVisible = false
        };

        internal Windows.UI.Xaml.Controls.Border ShadowScrim { get; } = new()
        {
            Width = 240,
            Height = 240,
            HorizontalAlignment = Windows.UI.Xaml.HorizontalAlignment.Right,
            VerticalAlignment = Windows.UI.Xaml.VerticalAlignment.Bottom,
            IsHitTestVisible = false
        };

        internal Microsoft.UI.Xaml.Controls.ProgressRing LoadingProgressRing { get; } = new()
        {
            HorizontalAlignment = Windows.UI.Xaml.HorizontalAlignment.Right,
            VerticalAlignment = Windows.UI.Xaml.VerticalAlignment.Bottom,
            Margin = new Windows.UI.Xaml.Thickness(24),
            Foreground = new Windows.UI.Xaml.Media.SolidColorBrush(Windows.UI.Colors.White),
            IsActive = true,
            IsHitTestVisible = false
        };

        private void InitializeComponent()
        {
            IsHitTestVisible = false;
            OverlayRoot.Children.Add(ShadowScrim);
            OverlayRoot.Children.Add(LoadingProgressRing);
        }
    }

    public sealed partial class FrameRateIndicator
    {
        internal Windows.UI.Xaml.Controls.Border FpsPillBorder { get; } = new()
        {
            IsHitTestVisible = false
        };

        internal Windows.UI.Xaml.Controls.Border FrameTimePillBorder { get; } = new()
        {
            IsHitTestVisible = false
        };

        internal Windows.UI.Xaml.Controls.TextBlock FpsValueTextBlock { get; } = new()
        {
            Text = "0"
        };

        internal Windows.UI.Xaml.Controls.TextBlock FpsUnitTextBlock { get; } = new()
        {
            Text = "fps"
        };

        internal Windows.UI.Xaml.Controls.TextBlock FrameTimeTextBlock { get; } = new()
        {
            Text = "--ms"
        };

        internal Windows.UI.Xaml.Controls.Border JitterBlock0 { get; } = new() { Opacity = 0 };
        internal Windows.UI.Xaml.Controls.Border JitterBlock1 { get; } = new() { Opacity = 0 };
        internal Windows.UI.Xaml.Controls.Border JitterBlock2 { get; } = new() { Opacity = 0 };
        internal Windows.UI.Xaml.Controls.Border JitterBlock3 { get; } = new() { Opacity = 0 };
        internal Windows.UI.Xaml.Controls.Border JitterBlock4 { get; } = new() { Opacity = 0 };
        internal Windows.UI.Xaml.Controls.Border JitterBlock5 { get; } = new() { Opacity = 0 };
        internal Windows.UI.Xaml.Controls.Border JitterBlock6 { get; } = new() { Opacity = 0 };
        internal Windows.UI.Xaml.Controls.Border JitterBlock7 { get; } = new() { Opacity = 0 };
        internal Windows.UI.Xaml.Controls.Border JitterBlock8 { get; } = new() { Opacity = 0 };
        internal Windows.UI.Xaml.Controls.Border JitterBlock9 { get; } = new() { Opacity = 0 };

        private void InitializeComponent()
        {
            HorizontalAlignment = Windows.UI.Xaml.HorizontalAlignment.Right;
            VerticalAlignment = Windows.UI.Xaml.VerticalAlignment.Bottom;
            IsHitTestVisible = false;
            Opacity = 0;

            Resources["IdleBackgroundBrush"] = new Windows.UI.Xaml.Media.AcrylicBrush
            {
                BackgroundSource = Windows.UI.Xaml.Media.AcrylicBackgroundSource.Backdrop,
                TintColor = Windows.UI.Color.FromArgb(255, 0x24, 0x28, 0x2E),
                TintOpacity = 0.38,
                TintLuminosityOpacity = 0.72,
                FallbackColor = Windows.UI.Color.FromArgb(0xCC, 0x24, 0x28, 0x2E)
            };
            Resources["SmoothBackgroundBrush"] = new Windows.UI.Xaml.Media.AcrylicBrush
            {
                BackgroundSource = Windows.UI.Xaml.Media.AcrylicBackgroundSource.Backdrop,
                TintColor = Windows.UI.Color.FromArgb(255, 0x9C, 0xD8, 0x17),
                TintOpacity = 0.56,
                TintLuminosityOpacity = 0.68,
                FallbackColor = Windows.UI.Color.FromArgb(0xE0, 0x9C, 0xD8, 0x17)
            };
            Resources["ModerateBackgroundBrush"] = new Windows.UI.Xaml.Media.AcrylicBrush
            {
                BackgroundSource = Windows.UI.Xaml.Media.AcrylicBackgroundSource.Backdrop,
                TintColor = Windows.UI.Color.FromArgb(255, 0xF7, 0xC6, 0x1A),
                TintOpacity = 0.56,
                TintLuminosityOpacity = 0.68,
                FallbackColor = Windows.UI.Color.FromArgb(0xE0, 0xF7, 0xC6, 0x1A)
            };
            Resources["PoorBackgroundBrush"] = new Windows.UI.Xaml.Media.AcrylicBrush
            {
                BackgroundSource = Windows.UI.Xaml.Media.AcrylicBackgroundSource.Backdrop,
                TintColor = Windows.UI.Color.FromArgb(255, 0xBF, 0x26, 0x1A),
                TintOpacity = 0.62,
                TintLuminosityOpacity = 0.78,
                FallbackColor = Windows.UI.Color.FromArgb(0xE0, 0xBF, 0x26, 0x1A)
            };

            Resources["DarkPillTextBrush"] = new Windows.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x11, 0x11, 0x11));
            Resources["DarkPillUnitTextBrush"] = new Windows.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0xBF, 0x11, 0x11, 0x11));
            Resources["LightPillTextBrush"] = new Windows.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF));
            Resources["LightPillUnitTextBrush"] = new Windows.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0xD9, 0xFF, 0xFF, 0xFF));
            Resources["IdlePillTextBrush"] = new Windows.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF));
            Resources["IdlePillUnitTextBrush"] = new Windows.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0xA6, 0xFF, 0xFF, 0xFF));
            Resources["BrightPillBorderBrush"] = new Windows.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0x22, 0x00, 0x00, 0x00));
            Resources["DarkPillBorderBrush"] = new Windows.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));

            var yellowBrush = new Windows.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xCC, 0x1A));
            var orangeBrush = new Windows.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xFF, 0x92, 0x14));
            var redBrush = new Windows.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xFF, 0x3B, 0x14));
            Resources["JitterYellowBrush"] = yellowBrush;
            Resources["JitterOrangeBrush"] = orangeBrush;
            Resources["JitterRedBrush"] = redBrush;

            FpsPillBorder.Background = (Windows.UI.Xaml.Media.Brush)Resources["IdleBackgroundBrush"];
            FrameTimePillBorder.Background = (Windows.UI.Xaml.Media.Brush)Resources["IdleBackgroundBrush"];
            FpsValueTextBlock.Foreground = (Windows.UI.Xaml.Media.Brush)Resources["IdlePillTextBrush"];
            FpsUnitTextBlock.Foreground = (Windows.UI.Xaml.Media.Brush)Resources["IdlePillUnitTextBrush"];
            FrameTimeTextBlock.Foreground = (Windows.UI.Xaml.Media.Brush)Resources["IdlePillTextBrush"];

            JitterBlock0.Background = yellowBrush;
            JitterBlock1.Background = orangeBrush;
            JitterBlock2.Background = orangeBrush;
            JitterBlock3.Background = redBrush;
            JitterBlock4.Background = redBrush;
            JitterBlock5.Background = redBrush;
            JitterBlock6.Background = redBrush;
            JitterBlock7.Background = redBrush;
            JitterBlock8.Background = redBrush;
            JitterBlock9.Background = redBrush;
        }
    }
}

namespace OhMyLockScreen.Controls.Update
{
    public sealed partial class UpdateDownloadProgressContent
    {
        private void InitializeComponent()
        {
        }
    }
}

namespace OhMyLockScreen.Services.Update
{
    public sealed class WindowsStoreUpdateSource
        : OhMyLockScreen.Abstractions.Services.Update.IStoreUpdateSource
    {
        public static readonly Uri DefaultStorePageUri = new("ms-windows-store://pdp/?ProductId=9PNH2X9K2V25");

        public WindowsStoreUpdateSource(Microsoft.Extensions.Logging.ILogger<WindowsStoreUpdateSource> logger)
        {
            _ = logger;
        }

        public Uri StorePageUri => DefaultStorePageUri;
        public Task<bool> CanSilentlyDownloadUpdatesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        public Task<OhMyLockScreen.Models.Update.IStoreUpdatePackageBatch?> CheckUpdatesAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult<OhMyLockScreen.Models.Update.IStoreUpdatePackageBatch?>(null);

        public Task<OhMyLockScreen.Models.Update.StoreUpdateOperationState> DownloadUpdatesAsync(
            OhMyLockScreen.Models.Update.IStoreUpdatePackageBatch batch,
            IProgress<OhMyLockScreen.Models.Update.StoreUpdateDownloadProgress>? progress,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(OhMyLockScreen.Models.Update.StoreUpdateOperationState.OtherError);

        public Task<OhMyLockScreen.Models.Update.StoreUpdateOperationState> DeployUpdatesAsync(
            OhMyLockScreen.Models.Update.IStoreUpdatePackageBatch batch,
            IProgress<OhMyLockScreen.Models.Update.StoreUpdateDownloadProgress>? progress,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(OhMyLockScreen.Models.Update.StoreUpdateOperationState.OtherError);

        public Task<bool> OpenStorePageAsync() => Task.FromResult(true);
    }
}
