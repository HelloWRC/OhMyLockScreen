using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OhMyLockScreen.Core;
using OhMyLockScreen.FutariNo.Helpers.Security;
using OhMyLockScreen.OhMyLockScreen_XamlTypeInfo;
using OhMyLockScreen.Services;
using OhMyLockScreen.Services.Display;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using OhMyLockScreen.Shared.Helpers.Serialization;
using Windows.ApplicationModel;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Hosting;
using Windows.UI.Xaml.Markup;

namespace OhMyLockScreen.Desktop;

internal static class Program
{
    [DllImport("combase.dll")]
    private static extern int RoInitialize(int mode);

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            Marshal.ThrowExceptionForHR(RoInitialize(0));
            using var self = Process.GetCurrentProcess();
            var family = Package.Current.Id.FamilyName;
            var actual = PackageProcess.Verify(self);
            nint? saverParent = null;
            if (args is ["--screensaver", var handle] && nint.TryParse(handle, out var parent))
            {
                if (actual != PackageProcess.ScreenSaverCapabilities(family)) return 2;
                saverParent = parent;
            }
            else if (args.Length != 1 || actual != args[0]) return 2;

            using var instance = new Mutex(false, DesktopWindows.InstanceName(family, saverParent), out var created);
            if (!created) return 2;

            var app = new DesktopApplication();
            using var manager = WindowsXamlManager.InitializeForCurrentThread();
            var queue = DispatcherQueue.GetForCurrentThread();
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(queue));
            var lifetime = RunAsync(app, queue, saverParent);
            if (!lifetime.IsCompleted) SceneWindow.Pump();
            return lifetime.GetAwaiter().GetResult();
        }
        catch (Exception error)
        {
            Trace.TraceError(error.ToString());
            return 1;
        }
    }

    private static async Task<int> RunAsync(DesktopApplication app, DispatcherQueue queue, nint? saverParent)
    {
        try
        {
            UwpConfiguration.Initialize();
            app.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("ms-appx:///OhMyLockScreen/ApplicationResources.xaml")
            });
            using var windows = new DesktopWindows(queue);
            using var host = IAppHost.Host = App.BuildHost(windows, saverParent.HasValue);
            await host.Services.GetRequiredService<SettingsService>().LoadSettingsAsync();
            host.Services.GetRequiredService<ISceneService>().Initialize();
            await host.StartAsync();
            try
            {
                if (saverParent is { } parent)
                    await windows.ShowScreenSaverAsync(host.Services.GetRequiredService<IMonitorSceneBindingService>(), parent);
                else
                    await windows.Completion;
            }
            catch (Exception error)
            {
                host.Services.GetRequiredService<ILogger<DesktopWindows>>().LogError(error, "桌面窗口创建失败");
                return 1;
            }
            finally
            {
                await host.StopAsync(TimeSpan.FromSeconds(5));
            }
            return 0;
        }
        catch (Exception error)
        {
            Trace.TraceError($"桌面窗口启动失败：{error}");
            return 1;
        }
        finally
        {
            IAppHost.Host = null;
            SceneWindow.PostQuitMessage(0);
        }
    }
}

internal sealed class DesktopApplication : Application, IXamlMetadataProvider
{
    private readonly XamlMetaDataProvider _metadata = new();

    public IXamlType GetXamlType(Type type) => _metadata.GetXamlType(type);
    public IXamlType GetXamlType(string fullName) => _metadata.GetXamlType(fullName);
    public XmlnsDefinition[] GetXmlnsDefinitions() => _metadata.GetXmlnsDefinitions();
}
