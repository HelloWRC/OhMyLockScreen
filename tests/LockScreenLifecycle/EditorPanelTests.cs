using FluentIcons.Common;
using Microsoft.Extensions.DependencyInjection;
using OhMyLockScreen.Controls.Components;
using OhMyLockScreen.Models.Editor;
using OhMyLockScreen.Services.Editor;
using OhMyLockScreen.Shared.Abstractions.Controls;
using OhMyLockScreen.Shared.Attributes;
using OhMyLockScreen.Shared.Extensions.Registry;
using OhMyLockScreen.Shared.Models.Scene;
using OhMyLockScreen.Shared.Services.Registry;
using OhMyLockScreen.Views.Editor;

public static class EditorPanelTests
{
    private const string PanelId = "test.panel";

    public sealed class ScopeMarker;

    public sealed class AsyncDependency : IAsyncDisposable
    {
        public TaskCompletionSource Released { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int DisposeCount { get; private set; }

        public ValueTask DisposeAsync()
        {
            DisposeCount++;
            return new ValueTask(Released.Task);
        }
    }

    [EditorPanelInfo("test.async", "异步依赖", Icon.Calendar, EditorDockGroup.BottomRight)]
    public sealed class AsyncPanel(AsyncDependency dependency) : EditorPanelPageBase
    {
        public AsyncDependency Dependency => dependency;
    }

    [EditorPanelInfo(PanelId, "测试", Icon.Calendar, EditorDockGroup.BottomLeft, true)]
    public sealed class TestPanel(ScopeMarker marker) : EditorPanelPageBase, IDisposable
    {
        public ScopeMarker Marker => marker;
        public int DisposeCount { get; private set; }
        public void Dispose() => DisposeCount++;
    }

    [EditorPanelInfo(PanelId, "重复", Icon.Calendar, EditorDockGroup.LeftBottom)]
    public sealed class DuplicatePanel : EditorPanelPageBase;

    public sealed class MissingInfo : EditorPanelPageBase;

    [EditorPanelInfo("hidden", "隐藏", Icon.Calendar, EditorDockGroup.LeftBottom)]
    private sealed class HiddenPanel : EditorPanelPageBase;

    internal static void Run(Action<string, Action> run)
    {
        run("Editor panels validate metadata and register transient pages per host", () =>
        {
            var services = new ServiceCollection();
            services.AddScoped<ScopeMarker>().AddEditorPanel<TestPanel>();
            Reject<DuplicatePanel>();
            Reject<MissingInfo>();
            Reject<HiddenPanel>();
            Reject<EditorPanelPageBase>();
            using var host = services.BuildServiceProvider();
            var registry = host.GetRequiredService<EditorPanelRegistry>();
            Check(registry.Panels.Single().PageType == typeof(TestPanel)
                  && registry.Find(PanelId)?.Info.Group == EditorDockGroup.BottomLeft,
                "Invalid registrations changed the panel registry.");
            Check(services.Single(item => item.ServiceType == typeof(TestPanel)).Lifetime == ServiceLifetime.Transient,
                "A panel was registered as a shared instance.");

            void Reject<T>() where T : EditorPanelPageBase
            {
                try
                {
                    services.AddEditorPanel<T>();
                }
                catch (ArgumentException)
                {
                    return;
                }
                throw new InvalidOperationException($"Unexpectedly registered {typeof(T)}.");
            }
        });

        run("Editor panels share live selection, preserve a paused session and release the old scope once", () =>
        {
            using var fixture = new SceneTests.Fixture(RegisterPanels);
            using var editor = fixture.Editor();
            var id = fixture.Service.ActiveSceneId;
            editor.Open(id);
            using var session = new EditorPanelSession(fixture.Services, editor);
            Check(session.TryGet(PanelId) == null, "A panel was created before it was requested.");
            var page = (TestPanel)session.GetOrCreate(PanelId);
            var context = page.Context;
            Check(session.GetOrCreate("omls.tree").Context == context && context.Scene == editor.Scene,
                "Panels did not receive the same editor context.");

            var clock = (ComponentSettings)editor.GetAllItems()
                .Single(item => item.Model is ComponentSettings { Id: ClockComponent.Id }).Model;
            var changes = 0;
            context.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(context.SelectedNode)) changes++;
            };
            editor.Select(clock);
            Check(context.SelectedNode == clock && changes == 1, "Selection was not forwarded once.");
            clock.Name = "Edited by a panel";
            var layer = context.Scene.Layers[0];
            Check(editor.SelectedItem!.Title == clock.Name && context.Move(clock, layer, 0)
                  && context.SelectedNode == clock && !context.Move(clock, context.Scene, 0),
                "A panel edit bypassed tree synchronization or hierarchy validation.");
            fixture.Service.FlushPending();
            Check(fixture.Service.Load(id).Layers[0].Children[0].Name == clock.Name,
                "The live panel edit did not persist.");

            session.Pause();
            var before = changes;
            editor.Select(layer);
            Check(!context.IsActive && !context.Select(clock) && changes == before, "A paused context was active.");
            session.Resume();
            session.Resume();
            Check(context.IsActive && context.SelectedNode == layer && changes == before + 1
                  && page == session.GetOrCreate(PanelId), "Resuming lost the panel instance or selection.");
            try
            {
                editor.Open(Guid.NewGuid());
                throw new InvalidOperationException("An unknown scene opened successfully.");
            }
            catch (KeyNotFoundException)
            {
                Check(context.IsActive && context.Select(clock), "A failed open disabled the current context.");
            }

            before = changes;
            editor.Open(fixture.Service.Create("Other").SceneId);
            Check(!context.IsActive && !context.Select(clock) && changes == before, "Selection crossed scenes.");
            session.Dispose();
            session.Dispose();
            Check(page.DisposeCount == 1 && session.TryGet(PanelId) == null, "The page was not released exactly once.");
            editor.Open(id);
            using var reopened = new EditorPanelSession(fixture.Services, editor);
            var replacement = (TestPanel)reopened.GetOrCreate(PanelId);
            Check(replacement != page && replacement.Marker != page.Marker && replacement.Context != context,
                "Reopening a scene reused a disposed page, scope or context.");
        });

        run("Editor panels detach before an asynchronous scope finishes disposing", () =>
        {
            using var fixture = new SceneTests.Fixture(services =>
            {
                RegisterPanels(services);
                services.AddScoped<AsyncDependency>().AddEditorPanel<AsyncPanel>();
            });
            using var editor = fixture.Editor();
            editor.Open(fixture.Service.ActiveSceneId);
            var session = new EditorPanelSession(fixture.Services, editor);
            var page = (TestPanel)session.GetOrCreate(PanelId);
            var dependency = ((AsyncPanel)session.GetOrCreate("test.async")).Dependency;
            var changes = 0;
            page.Context.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(IEditorContext.SelectedNode)) changes++;
                if (args.PropertyName == nameof(IEditorContext.IsActive)) session.Resume();
            };

            var cleanup = session.DisposeAsync().AsTask();
            try
            {
                Check(!cleanup.IsCompleted && dependency.DisposeCount == 1,
                    "The session did not await its asynchronous dependency.");
                editor.Select(editor.Scene!.Layers[0]);
                Check(!page.Context.IsActive && changes == 0 && session.TryGet(PanelId) == null
                      && !page.Context.Select(editor.Scene),
                    "The old session still accepted commands or observed selection during cleanup.");
            }
            finally
            {
                dependency.Released.SetResult();
                cleanup.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            }

            session.Dispose();
            Check(page.DisposeCount == 1 && dependency.DisposeCount == 1, "Scope cleanup ran more than once.");
        });

        run("Closed dock sides reserve only their rails and split groups share one divider", () =>
        {
            var layout = new EditorDockLayout { LeftRatio = 0.25, BottomRatio = 0.625 };
            EditorDockGeometry Measure(bool left, bool right, bool bottom = false) =>
                EditorDockGeometry.Measure(layout, 1400, 960, false, left, left, right, false, bottom, bottom);

            var closed = Measure(false, false);
            Check(closed.LeftInset == 48 && closed.RightInset == 48 && closed.Bottom.Size == 0,
                "Closing every panel left a gutter next to the canvas.");
            var leftOnly = Measure(true, false);
            var rightOnly = Measure(false, true);
            Check(leftOnly.RightInset == 48 && rightOnly.LeftInset == 48 && rightOnly.Right.Gap == 0,
                "An empty side or an unsplit group retained a divider.");
            var split = Measure(true, true, true);
            Check(split.Left is { Gap: 8, FirstRatio: 0.25 } && split.Bottom is { Gap: 8, FirstRatio: 0.625 },
                "The side or bottom split lost its divider or configured ratio.");
        });

        run("Dock splitters follow the pointer without rounding drift on long or reversed drags", () =>
        {
            const double height = 853;
            const double available = height - 2 - EditorDockGeometry.Gutter;
            var layout = new EditorDockLayout();
            DockBand Measure() => EditorDockGeometry.Measure(layout, 1200, height, false,
                true, true, false, false, false, false).Left;

            var start = Measure().FirstRatio * available;
            var down = new DockResizeAnchor(506.25, start, false);
            foreach (var delta in Enumerable.Range(1, 100).Concat([250, 900, 100, 1, 0, -1, -200, -900, 0]))
            {
                layout.LeftRatio = DockBand.SplitRatio(down.At(down.PointerStart + delta), available, EditorDockLayout.MinimumHeight);
                var actual = Measure().FirstRatio * available;
                var expected = Math.Clamp(start + delta, EditorDockLayout.MinimumHeight, available - EditorDockLayout.MinimumHeight);
                Check(Math.Abs(actual - expected) < 1e-8, $"Vertical splitter drifted at {delta} DIP.");
            }

            var up = new DockResizeAnchor(606.25, down.At(606.25), false);
            Check(up.At(506.25) == start, "A 100 DIP round trip did not return to the initial divider.");
            var bottom = new DockResizeAnchor(640, 256, true);
            Check(bottom.At(720) == 176 && bottom.At(560) == 336 && bottom.At(640) == 256,
                "Moving the bottom or right edge failed to reverse the resize direction.");
        });

        run("Dock transitions reverse from the current size and narrow windows preserve saved dimensions", () =>
        {
            var layout = new EditorDockLayout { LeftWidth = 400, RightWidth = 320, BottomHeight = 240, LeftRatio = 0.25 };
            EditorDockGeometry Measure(double width, double height) =>
                EditorDockGeometry.Measure(layout, width, height, false, true, true, true, false, true, false);

            var expanded = Measure(1400, 960);
            var midpoint = expanded.Interpolate(default, 0.5);
            var resumed = midpoint.Interpolate(expanded, 0.5);
            Check(midpoint.Left.Size == expanded.Left.Size / 2 && midpoint.Left.FirstRatio == expanded.Left.FirstRatio
                  && resumed.Left.Size == expanded.Left.Size * 0.75 && resumed.Interpolate(expanded, 1) == expanded
                  && resumed.Interpolate(default, 1) == default,
                "Reversing a dock transition jumped, changed the split ratio or left an inset at completion.");
            var narrow = Measure(612, 360);
            Check(612 - narrow.LeftInset - narrow.RightInset == 160 && narrow.Bottom.Size == 240
                  && narrow.Left.FirstRatio == 0.5 && Measure(1400, 960) == expanded,
                "A narrow window lost canvas space or overwrote the preferred sizes.");
        });

        run("Dock layout restores six groups, hidden and absent panels independently of scene data", () =>
        {
            using var fixture = new SceneTests.Fixture(RegisterPanels);
            using var editor = fixture.Editor();
            editor.Open(fixture.Service.ActiveSceneId);
            var saved = 0;
            fixture.Service.SceneSaved += (_, _) => saved++;
            var registrations = fixture.Services.GetRequiredService<EditorPanelRegistry>().Panels;
            var layout = new EditorDockLayout();
            layout.Restore(registrations);
            Check(layout.Items.Count == 4 && layout.Items.All(item => item.IsOpen && item.IsPinned),
                "Initial registration defaults were not applied.");
            foreach (var group in Enum.GetValues<EditorDockGroup>())
            {
                layout.Move(PanelId, group, 0);
                Check(layout.Items.First(item => item.Group == group).Id == PanelId
                      && layout.Items.Single(item => item.Group == group && item.IsOpen).Id == PanelId,
                    "The moved panel was duplicated or failed to activate.");
            }
            layout.Move(PanelId, EditorDockGroup.LeftTop, 0);
            layout.Toggle(PanelId);
            Check(layout.Find(PanelId) is { IsVisible: true, IsOpen: false }, "Collapsing removed the panel.");
            layout.SetPinned(PanelId, false);
            layout.Remove(PanelId);
            layout.LeftWidth = 416;
            layout.BottomHeight = 199;
            layout.LeftRatio = 0.7;
            fixture.Settings.Settings.EditorDockLayout = layout.Snapshot();
            layout.Show(PanelId);
            Check(!fixture.Settings.Settings.EditorDockLayout.Find(PanelId)!.IsVisible,
                "A layout snapshot shared mutable panel state.");
            fixture.Settings.ReloadSettings();
            layout = fixture.Settings.Settings.EditorDockLayout.Snapshot();
            layout.Restore(registrations.Where(panel => panel.Info.Id != PanelId));
            layout.Restore(registrations);
            Check(layout.Find(PanelId) is { IsVisible: false, IsPinned: false, Group: EditorDockGroup.LeftTop }
                  && layout.LeftWidth == 416 && layout.BottomHeight == 199 && layout.LeftRatio == 0.7,
                "Reopening with a temporarily absent plugin lost the user's layout.");
            foreach (var item in layout.Items) layout.Remove(item.Id);
            layout.Show(PanelId);
            Check(layout.Items.Single(item => item.IsVisible) is { Id: PanelId, IsOpen: true, IsPinned: false },
                "The last hidden panel did not return to its original mode.");
            layout.RightWidth = double.NaN;
            layout.BottomRatio = 2;
            layout.Items.Add(layout.Items.First() with { });
            layout.Restore(registrations);
            Check(layout.Items.Count == 4 && layout.RightWidth == EditorDockLayout.DefaultWidth && layout.BottomRatio == 0.5,
                "Invalid sizes or duplicate IDs survived layout restore.");
            fixture.Service.FlushPending();
            Check(saved == 0, "Changing the dock layout saved the scene.");
        });
    }

    private static void RegisterPanels(IServiceCollection services) => services
        .AddScoped<ScopeMarker>()
        .AddEditorPanel<SceneTreePanel>()
        .AddEditorPanel<ComponentLibraryPanel>()
        .AddEditorPanel<InspectorPanel>()
        .AddEditorPanel<TestPanel>();

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
