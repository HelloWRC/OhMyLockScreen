using CommunityToolkit.WinUI;
using Windows.System;
using Windows.UI.Core;
using Windows.UI.Core.Preview;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;

namespace RenderingPreview;

public sealed partial class App
{
    private static async Task VerifyWindowReopenAsync(DispatcherQueue mainQueue, bool manual)
    {
        var view = ApplicationView.GetForCurrentView();
        var window = Window.Current;
        var thread = Environment.CurrentManagedThreadId;
        var id = view.Id;
        var consolidated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var navigation = SystemNavigationManagerPreview.GetForCurrentView();
        var closed = false;
        void OnConsolidated(ApplicationView sender, ApplicationViewConsolidatedEventArgs args) => consolidated.TrySetResult();
        void OnClosed(object sender, CoreWindowEventArgs args) => closed = true;
        void OnRequested(object sender, SystemNavigationCloseRequestedPreviewEventArgs args) => Log("Title bar CloseRequested");

        window.Closed += OnClosed;
        view.Consolidated += OnConsolidated;
        navigation.CloseRequested += OnRequested;
        try
        {
            view.Title = "Editor close check";
            Log($"Closing editor window {id}, thread {thread}, manual={manual}");
            if (!manual) Require(await view.TryConsolidateAsync(), "Consolidate editor window");
            await consolidated.Task.WaitAsync(TimeSpan.FromSeconds(manual ? 90 : 6));
            await CollectAsync();
            Require(await mainQueue.EnqueueAsync(() => ApplicationViewSwitcher.TryShowAsStandaloneAsync(id).AsTask()),
                "Show previously closed window");
            await WaitUntilAsync(() => window.Visible, "Reopened window visible");
            Require(!closed && id == ApplicationView.GetForCurrentView().Id && thread == Environment.CurrentManagedThreadId,
                "Closing the app window did not tear down the view");
            Log($"Consolidated and reopened {id}, thread {thread}, Closed={closed}");
        }
        finally
        {
            navigation.CloseRequested -= OnRequested;
            view.Consolidated -= OnConsolidated;
            window.Closed -= OnClosed;
        }
    }

    private static Task CollectAsync() => Task.Run(() =>
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        GC.WaitForPendingFinalizers();
    }).WaitAsync(TimeSpan.FromSeconds(8));
}
