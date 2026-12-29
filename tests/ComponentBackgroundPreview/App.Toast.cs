using System.Reflection;
using OhMyLockScreen.Shared.Controls.UI;
using OhMyLockScreen.Shared.Helpers.UI;
using OhMyLockScreen.Shared.Models.UI;
using Windows.ApplicationModel.Core;
using Windows.Storage;
using Windows.System;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace ComponentBackgroundPreview;

public sealed partial class App
{
    private async void LaunchToastPreview()
    {
        var report = Path.Combine(ApplicationData.Current.LocalFolder.Path, "toast.txt");
        var main = Window.Current;
        main.Content = new WindowToastHost(main, new Frame());
        main.Activate();
        var frames = 0;
        var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnError(object sender, Windows.UI.Xaml.UnhandledExceptionEventArgs args) => failed.TrySetException(args.Exception);
        void OnFrame(object? sender, object args)
        {
            if (!main.Dispatcher.HasThreadAccess)
            {
                failed.TrySetException(new InvalidOperationException("Main view rendered on another dispatcher."));
            }

            frames++;
        }

        UnhandledException += OnError;
        // Keep a managed subscriber on the first view before the other view starts animating.
        CompositionTarget.Rendering += OnFrame;
        try
        {
            await WaitForToastAsync(() => frames > 0, "main view rendering");
            var second = CoreApplication.CreateNewView().Dispatcher;
            var id = 0;
            await second.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                Window.Current.Content = new WindowToastHost(Window.Current, new Frame());
                Window.Current.Activate();
                id = ApplicationView.GetForCurrentView().Id;
            });
            try
            {
                if (!await ApplicationViewSwitcher.TryShowAsStandaloneAsync(id))
                {
                    throw new InvalidOperationException("Cannot show the second view.");
                }

                Task? verification = null;
                await second.RunAsync(CoreDispatcherPriority.Normal, () =>
                {
                    // Unlike the startup view, CreateNewView has no generated Main to install this context.
                    SynchronizationContext.SetSynchronizationContext(
                        new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
                    verification = VerifyToastAsync(second, interrupt: true);
                });
                var completed = await Task.WhenAny(verification!, failed.Task);
                await completed;
                Check(true, "Second view completed, replaced and unloaded animated toasts on its dispatcher");
            }
            finally
            {
                await second.RunAsync(CoreDispatcherPriority.Normal, () => Window.Current.Close());
            }

            var before = frames;
            await VerifyToastAsync(main.Dispatcher, interrupt: false);
            Check(frames > before, "First view continues rendering after the other view closes");
            if (failed.Task.IsCompleted)
            {
                await failed.Task;
            }
        }
        catch (Exception exception)
        {
            _report.Add("FAIL: " + exception);
        }
        finally
        {
            CompositionTarget.Rendering -= OnFrame;
            UnhandledException -= OnError;
            File.WriteAllLines(report, _report);
            Exit();
        }
    }

    private static async Task VerifyToastAsync(CoreDispatcher dispatcher, bool interrupt)
    {
        if (!dispatcher.HasThreadAccess || !new UISettings().AnimationsEnabled)
        {
            throw new InvalidOperationException("Run on the owning dispatcher with system animations enabled.");
        }

        var window = Window.Current;
        var host = (WindowToastHost)window.Content;
        var token = typeof(ToastCard).GetField("_renderingToken", BindingFlags.Instance | BindingFlags.NonPublic);
        bool IsSubscribed(ToastCard card) => token?.GetValue(card) != null;

        async Task<ToastCard> ShowAsync()
        {
            var message = window.ShowToastRef(new ToastMessage("Rendering") { AutoClose = false });
            await WaitForToastAsync(() => Descendants(host.Toasts).OfType<ToastCard>().Any(), "card creation");
            var card = Descendants(host.Toasts).OfType<ToastCard>().Single();
            var body = card.Children.Single();
            var animated = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var observer = body.RegisterPropertyChangedCallback(UIElement.OpacityProperty, (_, _) =>
            {
                if (body.Opacity is > 0 and < 1)
                {
                    animated.TrySetResult(dispatcher.HasThreadAccess);
                }
            });
            try
            {
                if (!await animated.Task.WaitAsync(TimeSpan.FromSeconds(5)) || !IsSubscribed(card) || card.Message != message)
                {
                    throw new InvalidOperationException("Expected an active entrance on the owning dispatcher.");
                }
            }
            finally
            {
                body.UnregisterPropertyChangedCallback(UIElement.OpacityProperty, observer);
            }

            return card;
        }

        var card = await ShowAsync();
        await WaitForToastAsync(() => !IsSubscribed(card) && card.Children.Single().Opacity == 1, "entrance completion");
        await Task.Run(card.Message.Close);
        await WaitForToastAsync(() => !IsSubscribed(card) && host.Toasts.Messages.Count == 0, "dismissal from worker");
        if (!interrupt)
        {
            return;
        }

        card = await ShowAsync();
        card.Message.Close();
        if (!IsSubscribed(card))
        {
            throw new InvalidOperationException("Closing during entrance skipped the exit animation.");
        }

        await WaitForToastAsync(() => !IsSubscribed(card) && host.Toasts.Messages.Count == 0, "exit replacing entrance");

        card = await ShowAsync();
        window.Content = null;
        await WaitForToastAsync(() => !IsSubscribed(card) && !card.IsLoaded && !card.Message.IsOpen,
            "host unload during entrance");
    }

    private static async Task WaitForToastAsync(Func<bool> condition, string operation)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!condition())
        {
            if (timeout.IsCancellationRequested)
            {
                throw new TimeoutException(operation);
            }

            await Task.Delay(10);
        }
    }
}
