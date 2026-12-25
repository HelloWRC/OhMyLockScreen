using Windows.System;
using System.Diagnostics;
using OhMyLockScreen.FutariNo.Helpers.Security;
using Windows.UI.Xaml;

namespace OhMyLockScreen.Uwp;

internal static class Program
{
    private static void Main()
    {
        Application.Start(_ =>
        {
            using var self = Process.GetCurrentProcess();
            PackageProcess.Verify(self);
            SynchronizationContext.SetSynchronizationContext(
                new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            App.MetadataFactory = static () => new OhMyLockScreen_XamlTypeInfo.XamlMetaDataProvider();
            new App();
        });
    }
}
