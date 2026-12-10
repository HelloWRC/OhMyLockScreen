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
