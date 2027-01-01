using FluentIcons.Common;
using Microsoft.Extensions.DependencyInjection;
using OhMyLockScreen;
using OhMyLockScreen.Controls.Components;
using OhMyLockScreen.Core.Helpers;
using OhMyLockScreen.Models.Editor;
using OhMyLockScreen.Models.Features.Appearance;
using OhMyLockScreen.Models.Scene;
using OhMyLockScreen.Services.Editor;
using OhMyLockScreen.Services.Features.Appearance;
using OhMyLockScreen.Shared.Abstractions.Controls;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Attributes;
using OhMyLockScreen.Shared.Extensions.FeatureHost;
using OhMyLockScreen.Shared.Extensions.Registry;
using OhMyLockScreen.Shared.Models.FeatureHost;
using OhMyLockScreen.Shared.Models.Scene;
using OhMyLockScreen.Shared.Models.Scripting;
using OhMyLockScreen.Shared.Services.FeatureHost;
using OhMyLockScreen.Shared.Services.Registry;
using OhMyLockScreen.ViewModels;
using OhMyLockScreen.Views.Editor;
using Windows.UI;
using Windows.UI.Xaml.Media;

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

        run("Debug options gate the managed properties registry entry and cached page in the same session", () =>
        {
            const string id = "omls.managedProperties";
            using var fixture = new SceneTests.Fixture();
            var services = new ServiceCollection();
            App.ConfigureServices(services, desktop: null, screenSaver: false);
            services.AddSingleton(fixture.Settings);
            using var host = services.BuildServiceProvider();
            var registry = host.GetRequiredService<EditorPanelRegistry>();
            using var editor = fixture.Editor();
            editor.Open(fixture.Service.ActiveSceneId);
            using var session = new EditorPanelSession(host, editor);
            var tree = session.GetOrCreate("omls.tree");
            CheckHidden();
            fixture.Settings.Settings.IsDebugOptionsEnabled = true;
            Check(registry.Find(id)?.PageType == typeof(ManagedPropertiesPanel)
                && registry.Panels.Count(panel => panel.Info.Id == id) == 1 && session.TryGet(id) == null,
                "Enabling debug options did not expose one lazy panel.");
            var page = session.GetOrCreate(id);
            Check(page is ManagedPropertiesPanel && page.Context == tree.Context, "Debug panel lost the editor context.");
            session.Pause();
            fixture.Settings.Settings.IsDebugOptionsEnabled = false;
            session.Resume();
            CheckHidden();
            fixture.Settings.Settings.IsDebugOptionsEnabled = true;
            Check(session.GetOrCreate(id) == page && session.GetOrCreate("omls.tree") == tree,
                "Toggling debug options recreated cached pages.");

            void CheckHidden()
            {
                Check(registry.Find(id) == null && registry.Panels.All(panel => panel.Info.Id != id)
                    && session.TryGet(id) == null, "Disabled debug panel was discoverable.");
                try
                {
                    session.GetOrCreate(id);
                    throw new InvalidOperationException("Disabled debug page was resolved.");
                }
                catch (KeyNotFoundException)
                {
                }
            }
        });

        run("Managed properties follow replacement settings and distinguish names shared by two features", () =>
        {
            using var fixture = new SceneTests.Fixture(services =>
                services.AddFeature<OpacityFeature>().AddFeature<ShadowFeature>());
            using var view = new ManagedPropertiesViewModel(fixture.Registry, fixture.Services.GetRequiredService<FeatureRegistryService>());
            var original = new TextComponentSettings { Text = "original" };
            var component = new ComponentSettings { Id = TextComponent.Id, Settings = original };
            view.Select(component);
            var oldText = view.Groups.SelectMany(group => group.Rows).Single(row => row.Name == nameof(original.Text));
            var text = new TextComponentSettings { Text = "replacement" };
            component.Settings = text;
            original.Text = "stale";
            Check(oldText.BaseValue == "original" && view.Groups.SelectMany(group => group.Rows)
                .Single(row => row.Name == nameof(text.Text)).BaseValue == "replacement",
                "Replacing component settings kept the previous text subscription.");

            var opacity = new OpacityFeatureSettings { Opacity = 0.8 };
            var feature = new FeatureInfo { Id = OpacityFeature.Id, Settings = opacity };
            component.Features.Add(feature);
            component.Features.Add(new FeatureInfo { Id = ShadowFeature.Id, Settings = new ShadowFeatureSettings() });
            var groups = view.Groups.Where(group => group.Rows.Any(row => row.Name == nameof(opacity.Opacity))).ToArray();
            Check(groups.Length == 2 && groups[0].Title != groups[1].Title, "Feature groups with matching property names were merged.");
            var rows = groups.SelectMany(group => group.Rows).Where(row => row.Name == nameof(opacity.Opacity)).ToArray();
            var alpha = rows.Single(row => row.OwnerType == nameof(OpacityFeatureSettings));
            var shadow = rows.Single(row => row.OwnerType == nameof(ShadowFeatureSettings));
            Check(alpha.ValueType == "double" && alpha.DefaultValue == "1" && shadow.DefaultValue == "0.5",
                "The registration details came from the wrong property.");
            opacity.SetTemporaryValue(OpacityFeatureSettings.OpacityProperty, 0.3);
            opacity.Opacity = 0.6;
            Check(alpha.BaseValue == "0.6" && alpha.EffectiveValue == "0.3" && alpha.IsDifferent
                && shadow.EffectiveValue == "0.5" && !shadow.IsDifferent, "A masked edit changed the wrong row.");
            opacity.ClearTemporaryValue(OpacityFeatureSettings.OpacityProperty);
            Check(alpha.EffectiveValue == "0.6" && !alpha.IsDifferent, "Clearing the override did not update the row.");
            feature.Settings = new OpacityFeatureSettings { Opacity = 0.2 };
            opacity.Opacity = 0.9;
            Check(alpha.BaseValue == "0.6" && view.Groups.SelectMany(group => group.Rows)
                .Any(row => row.Name == nameof(opacity.Opacity) && row.BaseValue == "0.2"),
                "Replacing feature settings kept the old subscription.");
            var duplicate = new FeatureInfo { Id = OpacityFeature.Id, Settings = new OpacityFeatureSettings() };
            component.Features.Add(duplicate);
            var titles = view.Groups.Where(group => group.Rows.Any(row => row.OwnerType == nameof(OpacityFeatureSettings)))
                .Select(group => group.Title).ToArray();
            Check(titles.Length == 2 && titles[0] != titles[1], "Repeated feature instances had indistinguishable titles.");
            component.Features.Remove(duplicate);
            component.Features.Remove(feature);
            Check(view.Groups.SelectMany(group => group.Rows).Single(row => row.Name == nameof(opacity.Opacity))
                .BaseValue == "0.5", "Removing one feature dropped the other feature's property.");
        });

        run("Manual overrides survive reopening, validation errors and masked edits without triggering saves", () =>
        {
            var opacity = new OpacityFeatureSettings { Opacity = 0.8 };
            var layer = new LayerSettings { Features = [new FeatureInfo { Id = OpacityFeature.Id, Settings = opacity }] };
            var saves = 0;
            using var graph = new ObservableSettingsGraph(layer, (_, _, _) => saves++);
            using var view = new ManagedPropertiesViewModel(new([]), new([]));
            view.Select(layer);
            var row = view.Groups.SelectMany(group => group.Rows).Single(item => item.Name == nameof(opacity.Opacity));
            row.BeginEdit();
            Check(!row.CanUseNull && !row.HasTemporaryValue && row.TemporaryInput == "0.8", "Incorrect initial input.");
            row.ApplyTemporary();
            Check(row.HasTemporaryValue && !row.IsDifferent, "An equal override was treated as a clear.");
            row.ClearTemporary();
            Check(!row.HasTemporaryValue && !opacity.HasTemporaryValues, "Equal override could not be cleared.");

            row.TemporaryInput = "0.3";
            row.ApplyTemporary();
            Check(row.TemporaryError == "" && opacity.Opacity == 0.3 && opacity.BaseValues.Opacity == 0.8,
                "Applying the input modified the base value or did not update the renderer.");
            row.TemporaryInput = "invalid";
            row.ApplyTemporary();
            Check(row.TemporaryError.Length > 0 && opacity.Opacity == 0.3 && saves == 0,
                "Invalid input discarded the override or marked the layer dirty.");
            row.BeginEdit();
            Check(row.TemporaryError == "" && row.TemporaryInput == "0.3", "Reopening reused a rejected draft.");
            opacity.BaseValues.Opacity = 0.6;
            Check(row.BaseValue == "0.6" && row.EffectiveValue == "0.3" && saves == 1, "Masked edit was lost.");
            row.ClearTemporary();
            Check(!row.HasTemporaryValue && !row.IsDifferent && opacity.Opacity == 0.6 && saves == 1,
                "Clear failed to restore the latest base value or requested an extra save.");
        });

        run("Manual input distinguishes empty strings, literal null, explicit null and clearing across selections", () =>
        {
            using var view = new ManagedPropertiesViewModel(new([]), new([]));
            ManagedPropertyRow Edit(string name)
            {
                var row = view.Groups.SelectMany(group => group.Rows).Single(item => item.Name == name);
                row.BeginEdit();
                return row;
            }

            var layer = new LayerSettings { Name = "original" };
            view.Select(layer);
            var name = Edit(nameof(layer.Name));
            foreach (var text in new[] { "", "null" })
            {
                name.TemporaryInput = text;
                name.ApplyTemporary();
                name.BeginEdit();
                Check(name.TemporaryInput == text && layer.Name == text && layer.BaseValues.Name == "original",
                    "String input was interpreted as a null or a clear.");
            }
            view.Select(new LayerSettings { Name = "other" });
            var other = Edit(nameof(layer.Name));
            Check(other.TemporaryInput == "other" && !other.HasTemporaryValue && layer.Name == "null",
                "Changing selection transferred or cleared the previous instance's override.");

            var brush = new SolidColorBrush(Colors.White);
            var countdown = new CountdownComponentSettings { CountdownFontSize = 30, AccentBrush = brush };
            view.Select(new ComponentSettings { Id = CountdownComponent.Id, Settings = countdown });
            var size = Edit(nameof(countdown.CountdownFontSize));
            var accent = Edit(nameof(countdown.AccentBrush));
            foreach (var row in new[] { size, accent })
            {
                Check(row.CanUseNull, "Nullable property did not offer an explicit null.");
                row.UseNull = true;
                row.ApplyTemporary();
                row.BeginEdit();
                Check(row.UseNull && row.HasTemporaryValue && row.IsDifferent, "A temporary null was lost on reopen.");
            }
            Check(countdown.CountdownFontSize == null && countdown.AccentBrush == null, "Nullable overrides were ignored.");
            size.ClearTemporary();
            accent.ClearTemporary();
            Check(countdown.CountdownFontSize == 30 && ReferenceEquals(countdown.AccentBrush, brush),
                "Clearing null did not restore the original number and brush.");
            var source = Edit(nameof(countdown.Source));
            source.TemporaryInput = nameof(CountdownSource.Cycle);
            source.ApplyTemporary();
            var compact = Edit(nameof(countdown.Compact));
            compact.TemporaryInput = "true";
            compact.ApplyTemporary();
            Check(countdown.Source == CountdownSource.Cycle && countdown.Compact
                && countdown.BaseValues.Source == CountdownSource.Fixed && !countdown.BaseValues.Compact,
                "Enum or Boolean input changed the underlying configuration.");
        });

        run("Managed property grid rows and columns detach on selection changes and disposal", () =>
        {
            using var fixture = new SceneTests.Fixture();
            using var view = new ManagedPropertiesViewModel(fixture.Registry, new FeatureRegistryService([]));
            var row = new GridElement { Value = 2 };
            var column = new GridElement { Value = 3 };
            var layer = new LayerSettings { Kind = LayoutKind.Grid, Rows = [row] };
            view.Select(layer);
            layer.Columns.Add(column);
            var tracks = view.Groups.SelectMany(group => group.Rows).Where(item => item.Name == nameof(row.Value)).ToArray();
            Check(tracks.Length == 2, "A grid track was missing.");
            var rowValue = tracks.Single(item => item.BaseValue == "2");
            row.Value = 4;
            Check(rowValue.EffectiveValue == "4", "A nested row did not update.");
            layer.Rows.Clear();
            row.Value = 5;
            var columnValue = view.Groups.SelectMany(group => group.Rows).Single(item => item.Name == nameof(column.Value));
            Check(rowValue.BaseValue == "4" && columnValue.BaseValue == "3", "Removed row was still observed.");

            var nested = new GridElement { Value = 7 };
            var container = new ContainerComponentSettings { Kind = LayoutKind.Grid, Columns = [nested] };
            view.Select(new ComponentSettings { Id = ContainerComponent.Id, Settings = container });
            var current = view.Groups;
            column.Value = 8;
            layer.Rows.Add(row);
            var nestedValue = view.Groups.SelectMany(group => group.Rows).Single(item => item.Name == nameof(nested.Value));
            Check(ReferenceEquals(current, view.Groups) && columnValue.BaseValue == "3" && nestedValue.BaseValue == "7",
                "Previous selection affected the new grid.");
            view.Select(null);
            Check(view.Groups.Count == 0, "Clearing the selection left property groups visible.");
            view.Select(layer);
            var name = view.Groups.SelectMany(group => group.Rows).Single(item => item.Name == nameof(layer.Name));
            var before = name.BaseValue;
            view.Dispose();
            layer.Name = "after disposal";
            Check(name.BaseValue == before, "A closed debug panel still received updates.");
        });

        run("Error list tracks existing, changed, recovered and detached drivers across the entire scene", () =>
        {
            using var fixture = new SceneTests.Fixture(services => services.AddFeature<OpacityFeature>());
            using var editor = fixture.Editor();
            editor.Open(fixture.Service.ActiveSceneId);
            var layer = editor.Scene!.Layers[0];
            var row = new GridElement();
            layer.Rows.Add(row);
            var opacity = new OpacityFeatureSettings();
            var feature = new FeatureInfo { Id = OpacityFeature.Id, Settings = opacity };
            var component = new ComponentSettings { Id = TextComponent.Id, Name = "A", Features = [feature] };
            layer.Children.Add(component);
            var property = OpacityFeatureSettings.OpacityProperty;
            var diagnostic = new JsDriverError(JsDriverErrorKind.Runtime, "test", 2, 3);
            opacity.SetJsDriver(property, new JsDriverDefinition());
            opacity.SetJsDriverError(property, diagnostic);
            using var list = new DriverErrorList(editor, fixture.Registry);
            Check(list.Rows is [{ ObjectName: "A", Label: "不透明度", Line: "2" }] && list.Rows[0].Node == component,
                "Opening the list missed an existing error on an unselected feature.");
            component.Name = "B";
            var first = list.Rows.Single();
            opacity.SetJsDriverError(property, diagnostic);
            Check(list.Rows.Single() == first && first.ObjectName == "B", "Rename or duplicate notification failed.");
            opacity.SetJsDriverError(property, diagnostic with { Line = 5 });
            row.SetJsDriver(GridElement.ValueProperty, new JsDriverDefinition());
            row.SetJsDriverError(GridElement.ValueProperty, diagnostic);
            Check(list.Rows is [{ Line: "5" }, { Line: "2" }] && list.Rows[1].Node == layer,
                "A grid track did not resolve to its parent layer.");
            feature.Settings = new OpacityFeatureSettings();
            opacity.SetJsDriverError(property, diagnostic);
            Check(list.Rows.Single().Owner == row, "Detached feature kept publishing errors.");
            row.SetJsDriverError(GridElement.ValueProperty, null);
            Check(list.Rows.Count == 0, "Recovery retained a stale error.");
        });

        run("Editor reports detached driver owners without changing selection, including after resume", () =>
        {
            using var fixture = new SceneTests.Fixture(services => services.AddFeature<OpacityFeature>());
            using var editor = fixture.Editor();
            editor.Open(fixture.Service.ActiveSceneId);
            var layer = editor.Scene!.Layers[0];
            var row = new GridElement();
            var text = new TextComponentSettings();
            var feature = new FeatureInfo { Id = OpacityFeature.Id, Settings = new OpacityFeatureSettings() };
            var component = new ComponentSettings { Id = TextComponent.Id, Settings = text, Features = [feature] };
            layer.Rows.Add(row);
            layer.Children.Add(component);
            editor.Select(component);
            IReadOnlySet<object>? graph = null;
            editor.SettingsGraphChanged += objects => graph = objects;
            var opacity = feature.Settings!;
            feature.Settings = new OpacityFeatureSettings();
            Check(graph != null && !graph.Contains(opacity) && graph.Contains(feature.Settings),
                "Replacing feature settings retained the old driver owner.");
            component.Features.Remove(feature);
            Check(!graph!.Contains(feature) && !graph.Contains(feature.Settings) && graph.Contains(text),
                "Removing one feature lost another owner or left the removed one attached.");
            component.Settings = new TextComponentSettings();
            Check(!graph.Contains(text) && graph.Contains(component.Settings) && editor.SelectedModel == component,
                "Replacing component settings did not invalidate the driver owner.");
            editor.Select(layer);
            editor.Dispose();
            layer.Rows.Remove(row);
            editor.ResumeSceneObservation();
            Check(!graph.Contains(row) && graph.Contains(layer) && editor.SelectedModel == layer,
                "A grid track removed while paused was still considered live on resume.");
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
