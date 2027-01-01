using System.Reflection;
using CommunityToolkit.WinUI;
using Microsoft.Extensions.DependencyInjection;
using OhMyLockScreen;
using OhMyLockScreen.Controls.Editor;
using OhMyLockScreen.Controls.SceneManager;
using OhMyLockScreen.Core;
using OhMyLockScreen.Services;
using OhMyLockScreen.Abstractions.Services.Mcp;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using OhMyLockScreen.Shared.Controls.Scene;
using OhMyLockScreen.Shared.Controls.UI;
using OhMyLockScreen.Shared.Models.Scene;
using OhMyLockScreen.ViewModels;
using OhMyLockScreen.Views;
using OhMyLockScreen.Views.Editor;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Automation.Peers;
using Windows.UI.Xaml.Automation.Provider;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Hosting;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Shapes;

namespace RenderingPreview;

public sealed partial class App
{
    private sealed class DeferredPanelCleanup : IAsyncDisposable
    {
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Started { get; private set; }

        public ValueTask DisposeAsync()
        {
            Started = true;
            return new ValueTask(Release.Task);
        }
    }

    private static void TrackEditor(SceneEditorPage page)
    {
        EditorModels.Add(new WeakReference(page.ViewModel));
        if (!EditorPages.Any(reference => ReferenceEquals(reference.Target, page)))
        {
            EditorPages.Add(new WeakReference(page));
        }
    }

    private static async Task VerifyEditorAsync(Func<Task>? reopenWindow)
    {
        var window = Window.Current;
        var dispatcher = window.Dispatcher;
        var previous = window.Content;
        var frame = LoadTemplate<Frame>("Editor");
        var updates = new HashSet<DependencyProperty>();
        var cleanups = new List<Action>();
        var wrongThread = false;
        var closeWithEditorOpen = false;
        window.Content = new WindowToastHost(window, frame);
        try
        {
            Require(frame.Navigate(typeof(SceneManagerPage)), "open manager");
            var manager = (SceneManagerPage)frame.Content;
            ManagerPages.Add(new WeakReference(manager));
            var repeater = (Microsoft.UI.Xaml.Controls.ItemsRepeater)manager.FindName("ScenesRepeater");
            ScenePreviewCard? Card() => repeater.TryGetElement(0) as ScenePreviewCard;
            bool Ready() => Card() is { IsLoaded: true, Item.IsLoading: false } card
                && ElementCompositionPreview.GetElementVisual(card).ImplicitAnimations?.ContainsKey("Offset") == true;
            await WaitUntilAsync(Ready, "manager entrance");
            var scenes = IAppHost.GetRequiredService<ISceneService>();
            var saved = scenes.Load(Card()!.Item!.Id);
            var savedLayer = saved.Layers.First(item => item.IsVisible);
            savedLayer.SetTemporaryValue(LayerSettings.IsVisibleProperty, false);
            saved.Description = Guid.NewGuid().ToString();
            scenes.QueueSave(saved);
            await Task.Run(scenes.FlushPending);
            await WaitUntilAsync(() => Ready() && Card()!.Item!.Description == saved.Description, "manager background save");
            Log("Scene manager refreshed and armed offsets");
            if (reopenWindow == null)
            {
                Require(frame.Navigate(typeof(ScenePreviewPage), saved.SceneId, new SuppressNavigationTransitionInfo()),
                    "open full-screen preview");
                await WaitUntilAsync(() => frame.Content is ScenePreviewPage { IsLoaded: true }, "preview loaded");
                var presenter = (ScenePresenter)((ScenePreviewPage)frame.Content).FindName("RootScenePresenter");
                var previewLayer = presenter.Scene!.Layers.Single(item => item.NodeId == savedLayer.NodeId);
                Require(previewLayer.IsVisible && !previewLayer.HasTemporaryValues && !savedLayer.IsVisible,
                    "full-screen preview uses the saved layer while temporary visibility remains local");
                frame.GoBack(new SuppressNavigationTransitionInfo());
                await WaitUntilAsync(() => frame.Content == manager && Ready(), "return from preview");
                Log("Scene preview loaded base visibility after an unrelated save");
            }

            async Task OpenEditorAsync()
            {
                var edit = (Button)Card()!.FindName("EditButton");
                ((IInvokeProvider)new ButtonAutomationPeer(edit).GetPattern(PatternInterface.Invoke)).Invoke();
                await WaitUntilAsync(() => frame.Content is SceneEditorPage { IsLoaded: true }, "open from edit button");
            }
            await OpenEditorAsync();
            var editor = (SceneEditorPage)frame.Content;
            var model = editor.ViewModel;
            TrackEditor(editor);
            var dock = (EditorDockHost)editor.FindName("ComponentPanels");
            var viewport = (Grid)editor.FindName("SceneViewport");
            var transform = (CompositeTransform)((Grid)editor.FindName("CanvasStage")).RenderTransform;
            var outline = (Polygon)editor.FindName("SelectionOutline");
            bool Panels() => Subscribed(editor, "_panelRendering");
            bool Outlines() => Subscribed(editor, "_outlineRendering");
            bool Zoom() => Subscribed(editor, "_viewportRendering");
            bool Layout() => Subscribed(dock, "_layoutRendering");

            await WaitUntilAsync(() => editor.IsLoaded && model.Scene != null && !Panels(), "editor home");
            var scene = model.Scene!;
            if (reopenWindow == null)
            {
                Require(frame.Navigate(typeof(ScenePreviewPage), scene.SceneId, new SuppressNavigationTransitionInfo()),
                    "Preview the current edit");
                await WaitUntilAsync(() => !editor.IsLoaded && frame.Content is ScenePreviewPage { IsLoaded: true },
                    "Editor suspended during preview");
                frame.GoBack(new SuppressNavigationTransitionInfo());
                await WaitUntilAsync(() => editor.IsLoaded && !Panels(), "Return to the cached editor");
                Require(ReferenceEquals(frame.Content, editor) && ReferenceEquals(editor.ViewModel, model)
                    && ReferenceEquals(model.Scene, scene), "Temporary navigation must retain the live editor");
            }
            scene.Description = Guid.NewGuid().ToString();
            scenes.QueueSave(scene);
            model.RefreshSaveStatus();
            var pending = model.SaveStatus;
            await Task.Run(scenes.FlushPending);
            await WaitUntilAsync(() => model.SaveStatus != pending && !scenes.HasPendingChanges(scene.SceneId),
                "background save updates editor");
            var session = IAppHost.GetRequiredService<ISceneEditorSessionService>();
            Require(await Task.Run(() => session.RunOnDesktopUiAsync(() => dispatcher.HasThreadAccess)),
                "editor session dispatch from worker");
            Log("Editor background save and session dispatch");
            var layer = scene.Layers.First(item => item.IsVisible);
            var layerName = layer.Name;
            layer.SetTemporaryValue(LayerSettings.NameProperty, Guid.NewGuid().ToString());
            Require(!scenes.HasPendingChanges(scene.SceneId) && layer.BaseValues.Name == layerName,
                "temporary edits do not dirty the scene");
            var captureHost = (Panel)editor.FindName("CaptureHost");
            var screenshot = Task.Run(() => session.CaptureScreenshotAsync(null, 320, 180));
            await WaitUntilAsync(() => captureHost.Children.Count > 0, "MCP screenshot started");
            var snapshot = captureHost.FindDescendants().OfType<ScenePresenter>().Single().Scene!;
            Require(snapshot.Layers.Single(item => item.NodeId == layer.NodeId).Name == layerName,
                "MCP snapshot uses the base layer name");
            var button = editor.FindDescendants().OfType<Button>().Single(item =>
                item.Content is StackPanel panel && panel.Children.OfType<TextBlock>().Any(label => label.Text == "16:9 截图"));
            ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();
            await WaitUntilAsync(() => model.IsCapturingPreview, "manual screenshot started");
            Require((await screenshot).PngBytes.Length > 0, "MCP screenshot returned PNG");
            await WaitUntilAsync(() => !model.IsCapturingPreview && scene.PreviewImageBlobId != null
                && captureHost.Children.Count == 0, "manual screenshot completed");
            Require(layer.Name != layerName && scenes.Load(scene.SceneId).Layers.Single(item => item.NodeId == layer.NodeId).Name == layerName,
                "saving a manual preview leaves the temporary layer name out of scene data");
            layer.ClearTemporaryValue(LayerSettings.NameProperty);
            Log("MCP and manual screenshots isolate temporary properties");
            Observe(viewport, FrameworkElement.MarginProperty);
            Observe(outline, Polygon.PointsProperty);
            Observe(transform, CompositeTransform.ScaleXProperty);
            Observe((ColumnDefinition)dock.FindName("LeftColumn"), ColumnDefinition.WidthProperty);
            ((Pivot)editor.FindName("EditorNavigation")).SelectedIndex = (int)SceneEditorTab.Components;
            await WaitUntilAsync(() => model.ShowComponents && Panels(), "editor panel rendering");
            await WaitUntilAsync(() => !Panels() && dock.IsLoaded && viewport.Margin.Right > 48, "editor panels settled");

            JsDriverPanel? driverPanel = null;
            DeferredPanelCleanup? deferred = null;
            if (reopenWindow == null)
            {
                driverPanel = await VerifyJsDriversAsync(dock, model, layer, Layout);
                await WaitUntilAsync(() => !Layout() && !Panels(), "driver panel closed");
                Require(Subscribed(driverPanel, "_view"), "hidden driver panel retains its browser");
                // 模拟晚于 JS 面板打开的插件，逆序释放时先卡在插件的异步依赖上。
                var scope = (AsyncServiceScope)ReadField(driverPanel.Context, "_scope")!;
                deferred = scope.ServiceProvider.GetRequiredService<DeferredPanelCleanup>();
                cleanups.Add(() => deferred.Release.TrySetResult());
                await VerifyManagedPropertiesPanelAsync(dock, model, layer);
                await WaitUntilAsync(() => !Layout() && !Panels(), "debug panel closed");
            }

            model.Select(layer);
            Require(Outlines(), "editor outline scheduled");
            model.Select(scene);
            model.Select(layer);
            await WaitUntilAsync(() => !Outlines() && model.ShowSelection && outline.Points.Count == 4,
                "editor replacement selection outlined");

            model.SelectScreenResolution();
            model.SelectZoomPreset(1.25, animate: true);
            Require(Zoom(), "editor zoom scheduled");
            model.SelectZoomPreset(1.5, animate: true);
            await WaitUntilAsync(() => !Zoom() && transform.ScaleX == 1.5,
                "editor replacement zoom settled");

            if (reopenWindow != null)
            {
                await reopenWindow();
                Require(frame.Content == editor && model.ShowComponents && dispatcher.HasThreadAccess,
                    "Same editor and UI dispatcher after reopening");
            }

            var inspector = ((EditorDockPane)dock.FindName("RightTop")).Item!;
            var left = (Grid)dock.FindName("LeftArea");
            dock.Maximize(inspector);
            Require(Layout(), "dock animation scheduled");
            dock.Maximize(inspector);
            Require(!Layout(), "dock animation canceled before first frame");
            dock.Maximize(inspector);
            await WaitUntilAsync(() => !Layout() && left.Visibility == Visibility.Collapsed, "dock maximized");
            dock.Maximize(inspector);
            await WaitUntilAsync(() => !Layout() && left.Visibility == Visibility.Visible && viewport.ActualWidth > 0,
                "dock restored");

            model.Select(scene);
            model.SelectZoomPreset(2, animate: true);
            dock.Maximize(inspector);
            Require(Outlines() && Zoom() && Layout(), "editor work pending before navigation");
            var interrupted = session.CaptureScreenshotAsync(null, 320, 180);
            var unloaded = false;
            void OnUnloaded(object sender, RoutedEventArgs args) => unloaded = true;
            editor.Unloaded += OnUnloaded;
            try
            {
                frame.GoBack(new SuppressNavigationTransitionInfo());
                await WaitUntilAsync(() => unloaded && !dock.IsLoaded, "editor unloaded");
            }
            finally
            {
                editor.Unloaded -= OnUnloaded;
            }
            if (driverPanel != null)
            {
                Require(deferred!.Started && !Subscribed(driverPanel, "_view") && !Subscribed(driverPanel, "_core"),
                    "the UI thread releases the hidden driver browser before asynchronous scope disposal completes");
                deferred.Release.TrySetResult();
            }
            try
            {
                await interrupted;
                throw new InvalidOperationException("Pending screenshot survived editor unload");
            }
            catch (OperationCanceledException)
            {
                Require(captureHost.Children.Count == 0, "release screenshot on navigation");
            }
            Require(!Panels() && !Outlines() && !Zoom() && !Layout(),
                $"editor released subscriptions (panel={Panels()}, outline={Outlines()}, zoom={Zoom()}, dock={Layout()})");
            Require(!wrongThread && updates.Count == 4, "editor frames updated XAML on the owning dispatcher");
            await WaitUntilAsync(() => frame.Content == manager && Ready(), "cached manager re-entry");
            await OpenEditorAsync();
            await WaitUntilAsync(() => !manager.IsLoaded && !Panels(), "editor reopened and settled");
            var reopened = (SceneEditorPage)frame.Content;
            Require(!ReferenceEquals(reopened.ViewModel, model) && reopened.ViewModel.Scene?.SceneId == saved.SceneId,
                "Reopening a cached editor binds a new model for the requested scene");
            Require(ReferenceEquals(((ScenePresenter)reopened.FindName("EditorPresenter")).Scene, reopened.ViewModel.Scene),
                "The reopened editor canvas uses the new model");
            TrackEditor(reopened);
            DesktopNavigation.LeaveEditor(frame, scenes);
            await WaitUntilAsync(() => frame.Content == manager && !editor.IsLoaded, "normal editor return");
            await WaitUntilAsync(Ready, "offset armed on normal return");
            await OpenEditorAsync();
            await WaitUntilAsync(() => !manager.IsLoaded && !Panels(), "second editor settled");
            TrackEditor((SceneEditorPage)frame.Content);
            Log("Reopened from the scene card after normal Back");
            if (reopenWindow != null)
            {
                closeWithEditorOpen = true;
                return;
            }
            DesktopNavigation.LeaveEditor(frame, scenes);
            await WaitUntilAsync(() => frame.Content == manager && Ready() && !editor.IsLoaded, "second editor return");
            window.Content = previous;
            await WaitUntilAsync(() => !manager.IsLoaded, "manager unloaded");
        }
        finally
        {
            foreach (var cleanup in cleanups) cleanup();
            if (!closeWithEditorOpen) window.Content = previous;
        }

        void Observe(DependencyObject target, DependencyProperty property)
        {
            var token = target.RegisterPropertyChangedCallback(property, (_, _) =>
            {
                wrongThread |= !dispatcher.HasThreadAccess;
                updates.Add(property);
            });
            cleanups.Add(() => target.UnregisterPropertyChangedCallback(property, token));
        }

        static bool Subscribed(object owner, string name) => ReadField(owner, name) != null;

        static object? ReadField(object owner, string name)
        {
            var field = owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new MissingFieldException(owner.GetType().Name, name);
            return field.GetValue(owner);
        }
    }
}
