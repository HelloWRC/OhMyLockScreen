using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OhMyLockScreen.Core;
using OhMyLockScreen.FutariNo.Helpers.Security;
using OhMyLockScreen.OhMyLockScreen_XamlTypeInfo;
using OhMyLockScreen.Services;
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
            if (args.Length != 1 || PackageProcess.Verify(self) != args[0]) return 2;
            using var instance = new Mutex(false, $@"Local\{Package.Current.Id.FamilyName}.Desktop", out var created);
            if (!created) return 2;

            var app = new DesktopApplication();
            using var manager = WindowsXamlManager.InitializeForCurrentThread();
            var queue = DispatcherQueue.GetForCurrentThread();
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(queue));
            var lifetime = RunAsync(app, queue);
            if (!lifetime.IsCompleted) SceneWindow.Pump();
            return lifetime.GetAwaiter().GetResult();
        }
        catch (Exception error)
        {
            Trace.TraceError(error.ToString());
            return 1;
        }
    }

    private static async Task<int> RunAsync(DesktopApplication app, DispatcherQueue queue)
    {
        try
        {
            UwpConfiguration.Initialize();
            app.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("ms-appx:///OhMyLockScreen/ApplicationResources.xaml")
            });
            using var windows = new DesktopWindows(queue);
            using var host = IAppHost.Host = App.BuildHost(windows);
            await host.Services.GetRequiredService<SettingsService>().LoadSettingsAsync();
            host.Services.GetRequiredService<ISceneService>().Initialize();
            await host.StartAsync();
            await windows.Completion;
            await host.StopAsync(TimeSpan.FromSeconds(5));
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
