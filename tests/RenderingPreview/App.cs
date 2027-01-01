using System.Collections.ObjectModel;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.UI.Xaml.Controls;
using OhMyLockScreen.Core;
using OhMyLockScreen.Core.Abstractions.Services.LockScreenProvider;
using OhMyLockScreen.Core.Helpers;
using OhMyLockScreen.Core.Helpers.Serialization;
using OhMyLockScreen.Core.Models.LockScreenProvider;
using OhMyLockScreen.Helpers.UI;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using OhMyLockScreen.Shared.Controls.UI;
using OhMyLockScreen.Shared.Helpers.Serialization;
using OhMyLockScreen.Shared.Models.Scene;
using OhMyLockScreen.ViewModels;
using Windows.ApplicationModel.Activation;
using Windows.ApplicationModel.Core;
using Windows.Storage;
using Windows.System;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Hosting;
using Windows.UI.Xaml.Markup;
using Windows.UI.Xaml.Media;
using WinRT;
using WinRT.Interop;

namespace RenderingPreview;

public sealed partial class App : Application, IXamlMetadataProvider
{
    private readonly OhMyLockScreen.OhMyLockScreen_XamlTypeInfo.XamlMetaDataProvider _metadata = new();
    private static readonly string Report = Path.Combine(ApplicationData.Current.LocalFolder.Path, "rendering.txt");
    private static readonly List<WeakReference> EditorModels = [];
    private static readonly List<WeakReference> EditorPages = [];
    private static readonly List<WeakReference> ManagerPages = [];

    public IXamlType GetXamlType(Type type) => _metadata.GetXamlType(type);
    public IXamlType GetXamlType(string fullName) => _metadata.GetXamlType(fullName);
    public XmlnsDefinition[] GetXmlnsDefinitions() => _metadata.GetXmlnsDefinitions();

    private static void Main()
    {
        Start(_ =>
        {
            SynchronizationContext.SetSynchronizationContext(
                new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            new App();
        });
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        File.WriteAllText(Report, $"RUNNING A thread {Environment.CurrentManagedThreadId}\n");
        var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        UnhandledException += (_, error) =>
        {
            error.Handled = true;
            if (!failed.Task.IsCompleted) Log($"Unhandled on thread {Environment.CurrentManagedThreadId}: {error.Exception}");
            failed.TrySetException(error.Exception);
        };
        try
        {
            UwpConfiguration.Initialize();
            VerifyFileReplacement();
            AutoJsonPolymorphicRegistrationHelper.DiscoverAndRegisterForAssembly(typeof(SceneSettings).Assembly);
            AutoJsonPolymorphicRegistrationHelper.DiscoverAndRegisterForAssembly(typeof(OhMyLockScreen.App).Assembly);
            Resources = new ResourceDictionary { Source = new Uri("ms-appx:///Preview.xaml") };
            Window.Current.Content = LoadTemplate<Grid>("Root");
            Window.Current.Activate();
            Require(new UISettings().AnimationsEnabled, "System animations enabled");
            // Share a host like the application, without startup, telemetry, plugins or live lock-screen access.
            using (var host = new HostBuilder().ConfigureServices(services =>
            {
                OhMyLockScreen.App.ConfigureServices(services, null, false);
                services.AddSingleton<ILockScreenProviderRpc>(new PreviewProvider());
                services.AddScoped<DeferredPanelCleanup>();
            }).Build())
            {
                IAppHost.Host = host;
                IAppHost.GetRequiredService<ISceneService>().Initialize();
                await VerifyCharacterSpacingAsync();
                var originalViews = CoreApplication.Views.Count;
                var shutdowns = new List<Task>();
                await RunViewsAsync(false, failed, shutdowns, false);
                await RunViewsAsync(true, failed, shutdowns, args.Arguments == "rendering-user");
                await Task.WhenAll(shutdowns).WaitAsync(TimeSpan.FromSeconds(6));
                await WaitUntilAsync(() => CoreApplication.Views.Count == originalViews, "Secondary views removed");
                Log("Both secondary queues shut down and views removed");
                await CollectAsync();
                Log($"Retained editor models {EditorModels.Count(item => item.IsAlive)}/{EditorModels.Count}");
                Log($"Retained editor pages {EditorPages.Count(item => item.IsAlive)}/{EditorPages.Count}");
                Log($"Retained manager pages {ManagerPages.Count(item => item.IsAlive)}/{ManagerPages.Count}");
                Require(EditorPages.Count >= 2 && EditorPages.All(item => !item.IsAlive)
                    && ManagerPages.Count == 2 && ManagerPages.All(item => !item.IsAlive),
                    "Closed secondary views release cached editor and scene manager pages");
                Require(EditorModels.Count == 6 && EditorModels.All(item => !item.IsAlive),
                    "Closed editor models are collectible while the host is alive");
                var icon = LoadTemplate<ViewFluentIcon>("Icon");
                Window.Current.Content = icon;
                Require(icon.FontFamily.Source == new ViewFluentIconSource().FontFamily.Source,
                    "A creates icons after both secondary UI threads exited");
            }
            if (failed.Task.IsCompleted) await failed.Task;
            Log("PASS");
        }
        catch (Exception error)
        {
            Log("FAIL " + error);
        }
        finally
        {
            IAppHost.Host = null;
            Exit();
        }
    }

    private static void VerifyFileReplacement()
    {
        var path = Path.Combine(ApplicationData.Current.TemporaryFolder.Path, $"{Guid.NewGuid():N}.json");
        try
        {
            ConfigureFileHelper.SaveConfig(path, "first");
            using var reader = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            ConfigureFileHelper.SaveConfig(path, "second");
            Require(ConfigureFileHelper.LoadConfigUnWrapped<string>(reader) == "first"
                && ConfigureFileHelper.LoadConfigUnWrapped<string>(path, false) == "second",
                "Concurrent UWP readers see complete configuration snapshots");
            ConfigureFileHelper.LoadConfigUnWrapped<string>(path);
            using var backup = File.Open(path + ".bak", FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            ConfigureFileHelper.SaveConfig(path, "third");
            Require(ConfigureFileHelper.LoadConfigUnWrapped<string>(path) == "third"
                && ConfigureFileHelper.LoadConfigUnWrapped<string>(backup) == "second"
                && ConfigureFileHelper.LoadConfigUnWrapped<string>(path + ".bak", false) == "third",
                "Backup writes preserve snapshots held by UWP readers");
            Log("AppContainer replaced open settings and backup snapshots");
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".bak");
        }
    }

    private static async Task RunViewsAsync(bool reverse, TaskCompletionSource failed, List<Task> shutdowns, bool manual)
    {
        var first = Window.Current.Dispatcher;
        var mainQueue = DispatcherQueue.GetForCurrentThread();
        var shutdown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        shutdowns.Add(shutdown.Task);
        var frames = 0;
        void OnFrame(object? sender, object args)
        {
            if (!first.HasThreadAccess)
            {
                failed.TrySetException(new InvalidOperationException("A rendered on B"));
            }
            frames++;
        }

        // Deliberately exercise the managed projection in A, just as another component or plugin can.
        void Subscribe()
        {
            Require(first.HasThreadAccess, "Subscribe on A");
            CompositionTarget.Rendering += OnFrame;
            Log($"Managed subscription on thread {Environment.CurrentManagedThreadId}");
        }
        if (!reverse) Subscribe();
        var second = CoreApplication.CreateNewView().Dispatcher;
        try
        {
            if (!reverse) await WaitUntilAsync(() => frames > 0, "A first frame");
            var id = 0;
            await second.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                Current.Resources = new ResourceDictionary { Source = new Uri("ms-appx:///Preview.xaml") };
                Window.Current.Content = LoadTemplate<Grid>("Root");
                Window.Current.Activate();
                id = ApplicationView.GetForCurrentView().Id;
                DispatcherQueue.GetForCurrentThread().ShutdownCompleted += (_, _) => shutdown.TrySetResult();
            });
            Require(await ApplicationViewSwitcher.TryShowAsStandaloneAsync(id).AsTask().WaitAsync(TimeSpan.FromSeconds(8)), "Show B");
            Task? verification = null;
            await second.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                SynchronizationContext.SetSynchronizationContext(
                    new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
                verification = VerifyViewAsync();
            });
            try
            {
                var result = await Task.WhenAny(verification!, failed.Task).WaitAsync(TimeSpan.FromSeconds(manual ? 120 : 45));
                await result;
                await WaitUntilAsync(() => frames > 0, "A while B open");
            }
            catch (Exception error)
            {
                Log($"Verification failed before closing the secondary view: {error}");
                throw;
            }
            finally
            {
                await second.RunAsync(CoreDispatcherPriority.Normal, () =>
                {
                    if (!reverse) Window.Current.Content = null;
                    Window.Current.Close();
                });
            }

            var before = frames;
            await WaitUntilAsync(() => frames > before, "A after B teardown");
            Log("A still rendering after direct Window.Close on B");
        }
        finally
        {
            CompositionTarget.Rendering -= OnFrame;
        }

        async Task VerifyViewAsync()
        {
            Require(second.HasThreadAccess && !first.HasThreadAccess, "Distinct UI dispatchers");
            Log($"B thread {Environment.CurrentManagedThreadId}, reverse={reverse}");
            if (reverse) VerifyRepeaterShutdown(failed);
            var source = new ViewFluentIconSource();
            Require(source.FontFamily.Source.Contains("Size20.otf"), "B can create an icon source");
            await VerifyCardsAsync(reverse ? () => first.RunAsync(CoreDispatcherPriority.Normal, Subscribe).AsTask() : null);
            await VerifyCaptureAsync();
            await VerifyPresentersAsync();
            Log("Component visibility and rotation");
            if (!reverse) await VerifyDriverFrameRateSettingsAsync();
            await VerifyEditorAsync(reverse ? () => VerifyWindowReopenAsync(mainQueue, manual) : null);
            Log("Editor panel, outline, zoom and docking");
        }
    }

    private static void VerifyRepeaterShutdown(TaskCompletionSource failed)
    {
        // 只保留原生引用，允许托管投影在窗口合并期间被回收。
        var cards = LoadTemplate<ItemsRepeater>("Cards");
        cards.ItemsSource = new ObservableCollection<SceneCardItem>();
        var native = cards.As<IWeakReferenceSource>().GetWeakReference()
            .Resolve(new Guid("00000000-0000-0000-C000-000000000046"))
            ?? throw new InvalidOperationException("Cannot retain the native repeater.");
        DispatcherQueue.GetForCurrentThread().ShutdownStarting += (_, _) =>
        {
            try
            {
                var repeater = MarshalInspectable<ItemsRepeater>.FromAbi(native.ThisPtr);
                Require(repeater.ItemsSource == null, "secondary view released native repeater source");
            }
            catch (Exception error)
            {
                failed.TrySetException(error);
            }
            finally
            {
                native.Dispose();
            }
        };
    }

    private static async Task VerifyCardsAsync(Func<Task>? subscribeFirst)
    {
        var window = Window.Current;
        var cards = LoadTemplate<ItemsRepeater>("Cards");
        var items = new ObservableCollection<SceneCardItem>();
        cards.ItemsSource = items;
        var controller = new SceneListMotionController(cards);
        var subscription = typeof(SceneListMotionController).GetField("_rendering", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(nameof(SceneListMotionController), "_rendering");
        bool Rendering() => subscription.GetValue(controller) != null;
        controller.Attach(window.Dispatcher);
        var detached = false;
        cards.Unloaded += (_, _) =>
        {
            controller.Detach();
            detached = true;
        };
        window.Content = cards;
        try
        {
            items.Add(new SceneCardItem(Guid.NewGuid()) { Name = "One" });
            items.Add(new SceneCardItem(Guid.NewGuid()) { Name = "Two" });
            cards.UpdateLayout();
            if (subscribeFirst != null)
            {
                await WaitUntilAsync(() => cards.TryGetElement(1) != null, "B realized cards");
                controller.QueueRealizedCardsEntrance();
                var visual = ElementCompositionPreview.GetElementVisual(cards.TryGetElement(0));
                Require(Rendering() && visual.Opacity == 0 && visual.ImplicitAnimations == null, "B subscribed before A");
                await subscribeFirst();
            }
            await VerifySettledAsync("Initial entrance");
            controller.QueueRealizedCardsEntrance();
            var active = subscription.GetValue(controller);
            controller.QueueRealizedCardsEntrance();
            Require(active != null && ReferenceEquals(active, subscription.GetValue(controller)),
                "Replacing a pending entrance keeps one subscription");
            await VerifySettledAsync("Cached entrance replacement");
            controller.QueueRealizedCardsEntrance();
            Require(Rendering(), "Pending entrance before unload");
            window.Content = LoadTemplate<Grid>("Root");
            await WaitUntilAsync(() => detached && !cards.IsLoaded, "Unload cards");
            Require(!Rendering(), "Unloading releases the pending subscription");
            controller.Attach(window.Dispatcher);
            window.Content = cards;
            await WaitUntilAsync(() => cards.IsLoaded, "Reload cards");
            controller.QueueRealizedCardsEntrance();
            await VerifySettledAsync("Reattached entrance");
        }
        finally
        {
            controller.Detach();
            window.Content = LoadTemplate<Grid>("Root");
        }

        async Task VerifySettledAsync(string stage)
        {
            await WaitUntilAsync(() => !Rendering() && Enumerable.Range(0, items.Count).All(index =>
            {
                if (cards.TryGetElement(index) is not FrameworkElement { IsLoaded: true } card) return false;
                var visual = ElementCompositionPreview.GetElementVisual(card);
                return visual.ImplicitAnimations?.ContainsKey("Offset") == true && visual.Opacity == 1
                    && visual.Properties.TryGetVector3("Translation", out var offset) == Windows.UI.Composition.CompositionGetValueStatus.Succeeded
                    && offset.Length() < 0.01f;
            }), stage);
            Log(stage + " and offset armed");
        }
    }

    private static async Task VerifyCaptureAsync()
    {
        var host = (Grid)Window.Current.Content;
        var scene = new SceneSettings();
        Task<SceneScreenshotCapture.CapturedPngResult> Capture(CancellationToken token)
        {
            var previous = SynchronizationContext.Current;
            try
            {
                SynchronizationContext.SetSynchronizationContext(null);
                return SceneScreenshotCapture.CapturePngBytesAsync(scene, null, host, 320, 180, 320, 180, token);
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previous);
            }
        }
        using var cancellation = new CancellationTokenSource();
        var canceled = Capture(cancellation.Token);
        await WaitUntilAsync(() => host.Children.Count == 1 || canceled.IsCompleted, "Capture started");
        if (canceled.IsCompleted) await canceled;
        Require(host.Children.Count == 1, "Screenshot awaiting frames");
        await Task.Run(cancellation.Cancel);
        try
        {
            await canceled;
            throw new InvalidOperationException("Screenshot was not canceled");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            Require(host.Children.Count == 0, "Cancel releases screenshot host");
        }
        var result = await Capture(default);
        Require(result.PngBytes.Length > 0 && host.Children.Count == 0, "Replacement screenshot");
        Log("Worker cancellation and replacement screenshot");
    }

    private static T LoadTemplate<T>(string key) where T : FrameworkElement =>
        (T)((DataTemplate)Current.Resources[key]).LoadContent();

    private sealed class PreviewProvider : ILockScreenProviderRpc
    {
        public Task<LockScreenProviderResponse> QueryLockScreenProviderAsync(string requestId, CancellationToken token) =>
            Task.FromResult(new LockScreenProviderResponse(requestId, true, false, null, null));

        public Task<LockScreenProviderResponse> SetLockScreenProviderEnabledAsync(string requestId, bool enabled,
            CancellationToken token) => throw new NotSupportedException();

        public Task<LockScreenProviderResponse> RestartExplorerAsync(string requestId, CancellationToken token) =>
            throw new NotSupportedException();
    }

    private static void Log(string message) => File.AppendAllText(Report, message + "\n");

    private static void Require(bool condition, string operation)
    {
        if (!condition) throw new InvalidOperationException(operation);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string operation)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        while (!condition())
        {
            if (timeout.IsCancellationRequested) throw new TimeoutException(operation);
            await Task.Delay(10);
        }
    }
}
