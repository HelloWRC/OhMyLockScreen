using System.Runtime.InteropServices;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace OhMyLockScreen.Services.Diagnostics;

internal static class DebugExceptionTriggers
{
    internal static void ReportWinRtError(bool parseXaml) =>
        Marshal.ThrowExceptionForHR(ReportDebugError(parseXaml ? 1 : 0));

    [DllImport("OhMyLockScreen.NativeStack.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int ReportDebugError(int parseXaml);

    internal static void TriggerLayoutCycle(Border target)
    {
        // Invalidate only the invisible fixture. Stop on the first error or after a bounded number of passes.
        var app = Application.Current!;
        int remaining = 120;
        target.SizeChanged += Resize;
        target.Unloaded += OnUnloaded;
        app.UnhandledException += OnError;
        ToggleWidth();

        void ToggleWidth() => target.Width = target.Width == 10 ? 20 : 10;

        void Resize(object sender, SizeChangedEventArgs args)
        {
            if (--remaining > 0)
                ToggleWidth();
            else
                Stop();
        }

        void OnError(object sender, Windows.UI.Xaml.UnhandledExceptionEventArgs args)
        {
            if (target.Dispatcher.HasThreadAccess)
                Stop();
        }

        void OnUnloaded(object sender, RoutedEventArgs args) => Stop();

        void Stop()
        {
            target.SizeChanged -= Resize;
            target.Unloaded -= OnUnloaded;
            app.UnhandledException -= OnError;
        }
    }
}
