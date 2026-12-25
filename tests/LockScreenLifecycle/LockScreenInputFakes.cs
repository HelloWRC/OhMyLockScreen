using Windows.Devices.Input;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Input;
using Windows.UI.Xaml.Input;

namespace Windows.UI.Input
{
    public sealed record PointerPoint(Point Position, ulong Timestamp, PointerPointProperties Properties);

    public sealed record PointerPointProperties(bool IsLeftButtonPressed);
}

namespace Windows.UI.Xaml.Input
{
    public sealed record Pointer(uint PointerId, PointerDeviceType PointerDeviceType);
    public delegate void PointerEventHandler(object sender, PointerRoutedEventArgs args);
    public delegate void KeyEventHandler(object sender, KeyRoutedEventArgs args);

    public sealed class PointerRoutedEventArgs(Pointer pointer, PointerPoint point, DependencyObject source) : EventArgs
    {
        public Pointer Pointer => pointer;
        public DependencyObject OriginalSource => source;
        public bool Handled { get; set; }

        public PointerPoint GetCurrentPoint(UIElement relativeTo) => point;
    }
}

namespace Windows.UI.Xaml
{
    public sealed class RoutedEvent;

    public partial class UIElement
    {
        public static readonly RoutedEvent PointerMovedEvent = new();
        public static readonly RoutedEvent PointerPressedEvent = new();
        public static readonly RoutedEvent PointerReleasedEvent = new();
        public static readonly RoutedEvent PointerWheelChangedEvent = new();
        public static readonly RoutedEvent KeyDownEvent = new();
        private readonly Dictionary<RoutedEvent, PointerEventHandler?> _pointerHandlers = [];
        private event KeyEventHandler? HandledKeyDown;
        public int HandledInputSubscribers => _pointerHandlers.Values.Sum(handler => handler?.GetInvocationList().Length ?? 0)
            + (HandledKeyDown?.GetInvocationList().Length ?? 0);
        public event UwpEventHandler<PointerRoutedEventArgs>? PointerPressed;
        public event UwpEventHandler<PointerRoutedEventArgs>? PointerEntered;
        public event UwpEventHandler<PointerRoutedEventArgs>? PointerMoved;
        public event UwpEventHandler<PointerRoutedEventArgs>? PointerExited;
        public event UwpEventHandler<PointerRoutedEventArgs>? PointerReleased;
        public event UwpEventHandler<PointerRoutedEventArgs>? PointerCanceled;
        public event UwpEventHandler<PointerRoutedEventArgs>? PointerCaptureLost;
        public event UwpEventHandler<KeyRoutedEventArgs>? KeyDown;
        public int PointerSubscribers => PointerPressed?.GetInvocationList().Length ?? 0;
        public int KeySubscribers => KeyDown?.GetInvocationList().Length ?? 0;
        public Pointer? CapturedPointer { get; private set; }
        public bool FailPointerCapture { get; set; }

        public bool CapturePointer(Pointer pointer)
        {
            if (FailPointerCapture || CapturedPointer != null)
            {
                return false;
            }

            CapturedPointer = pointer;
            return true;
        }

        public void ReleasePointerCapture(Pointer pointer)
        {
            if (CapturedPointer?.PointerId == pointer.PointerId)
            {
                CapturedPointer = null;
                RaisePointer(PointerCaptureLost, pointer, default, 0);
            }
        }

        // A stand-in for input arriving at the page after component routing.
        // Actual Button/Slider class handling belongs to the native UWP runtime.
        public PointerRoutedEventArgs PressPointer(
            PointerDeviceType deviceType, bool handled = false, uint id = 1,
            Point position = default, ulong timestamp = 0, bool leftButton = true)
        {
            var args = RaisePointer(PointerPressed, new(id, deviceType), position, timestamp, leftButton, handled);
            _pointerHandlers.GetValueOrDefault(PointerPressedEvent)?.Invoke(this, args);
            return args;
        }

        public void AddHandler(RoutedEvent routedEvent, PointerEventHandler handler, bool handledEventsToo)
        {
            if (!handledEventsToo)
            {
                throw new NotSupportedException();
            }

            _pointerHandlers[routedEvent] = _pointerHandlers.GetValueOrDefault(routedEvent) + handler;
        }

        public void RemoveHandler(RoutedEvent routedEvent, PointerEventHandler handler)
        {
            _pointerHandlers[routedEvent] = _pointerHandlers.GetValueOrDefault(routedEvent) - handler;
        }

        public void AddHandler(RoutedEvent routedEvent, KeyEventHandler handler, bool handledEventsToo)
        {
            if (routedEvent != KeyDownEvent || !handledEventsToo)
            {
                throw new NotSupportedException();
            }

            HandledKeyDown += handler;
        }

        public void RemoveHandler(RoutedEvent routedEvent, KeyEventHandler handler) => HandledKeyDown -= handler;

        public void WheelPointer(Pointer pointer)
        {
            var args = RaisePointer(null, pointer, default, 0, handled: true);
            _pointerHandlers.GetValueOrDefault(PointerWheelChangedEvent)?.Invoke(this, args);
        }

        public PointerRoutedEventArgs MovePointer(Pointer pointer, Point position, ulong timestamp, bool handled = false)
        {
            var args = RaisePointer(PointerMoved, pointer, position, timestamp, handled: handled);
            _pointerHandlers.GetValueOrDefault(PointerMovedEvent)?.Invoke(this, args);
            return args;
        }

        public void ExitPointer(Pointer pointer, Point position) => RaisePointer(PointerExited, pointer, position, 0);

        public void EnterPointer(Pointer pointer, Point position) => RaisePointer(PointerEntered, pointer, position, 0);

        public PointerRoutedEventArgs ReleasePointer(Pointer pointer, Point position = default, ulong timestamp = 0)
        {
            var args = RaisePointer(PointerReleased, pointer, position, timestamp);
            _pointerHandlers.GetValueOrDefault(PointerReleasedEvent)?.Invoke(this, args);
            return args;
        }

        public void CancelPointer(Pointer pointer) => RaisePointer(PointerCanceled, pointer, default, 0);

        private PointerRoutedEventArgs RaisePointer(
            UwpEventHandler<PointerRoutedEventArgs>? handler, Pointer pointer, Point position, ulong timestamp,
            bool leftButton = false, bool handled = false)
        {
            var args = new PointerRoutedEventArgs(pointer, new(position, timestamp, new(leftButton)), this) { Handled = handled };
            if (!args.Handled)
            {
                handler?.Invoke(this, args);
            }
            return args;
        }

        public KeyRoutedEventArgs PressKey(VirtualKey key, bool handled = false)
        {
            var args = new KeyRoutedEventArgs(key, this) { Handled = handled };
            if (!args.Handled)
            {
                KeyDown?.Invoke(this, args);
            }
            HandledKeyDown?.Invoke(this, args);
            return args;
        }

        public Action CaptureKeyDown(VirtualKey key)
        {
            var handler = KeyDown;
            return () => handler?.Invoke(this, new KeyRoutedEventArgs(key, this));
        }
    }
}

namespace OhMyLockScreen.Services.LockScreenProvider
{
    internal sealed class SecondaryLockScreenIslandManager : IDisposable
    {
        internal static Func<Windows.UI.Xaml.Window?, IReadOnlyList<OhMyLockScreen.Models.Display.DisplayMonitorInfo>, OhMyLockScreen.Models.Display.DisplayMonitorInfo?>? HostMonitorResolverOverride { get; set; }
        internal static List<SecondaryLockScreenIslandManager> CreatedInstances { get; } = [];

        internal bool WaitForLockBand { get; }
        internal bool UseDesktopPreviewWindowStyle { get; }
        internal Action RequestPrimaryDismissal { get; }
        internal bool Started { get; private set; }
        internal bool DismissalBegunFromPrimary { get; private set; }
        internal bool Disposed { get; private set; }

        internal SecondaryLockScreenIslandManager(
            Windows.UI.Xaml.Window primaryWindow,
            OhMyLockScreen.Shared.Abstractions.Services.Scene.ISceneService? scenes,
            OhMyLockScreen.Services.Display.IDisplayTopologyService? displayTopology,
            OhMyLockScreen.Services.Display.IMonitorSceneBindingService? monitorBindings,
            Action requestPrimaryDismissal,
            bool waitForLockBand = true,
            bool useDesktopPreviewWindowStyle = false)
        {
            _ = primaryWindow;
            _ = scenes;
            _ = displayTopology;
            _ = monitorBindings;
            RequestPrimaryDismissal = requestPrimaryDismissal;
            WaitForLockBand = waitForLockBand;
            UseDesktopPreviewWindowStyle = useDesktopPreviewWindowStyle;
            CreatedInstances.Add(this);
        }

        internal static OhMyLockScreen.Models.Display.DisplayMonitorInfo? TryResolveHostMonitor(
            Windows.UI.Xaml.Window? window,
            IReadOnlyList<OhMyLockScreen.Models.Display.DisplayMonitorInfo> monitors)
        {
            if (HostMonitorResolverOverride != null)
            {
                return HostMonitorResolverOverride(window, monitors);
            }

            return monitors.FirstOrDefault(static m => m.IsPrimary) ?? monitors.FirstOrDefault();
        }

        internal Task StartAsync()
        {
            Started = true;
            return Task.CompletedTask;
        }

        internal void ReloadActiveScene() { }
        internal void ReloadSceneIfBound(Guid sceneId) => _ = sceneId;
        internal void BeginDismissalFromPrimary() => DismissalBegunFromPrimary = true;
        public void Dispose() => Disposed = true;
    }
}
