using Microsoft.Extensions.Logging.Abstractions;
using OhMyLockScreen.Core.Plugins;
using OhMyLockScreen.Desktop;
using OhMyLockScreen.Services;
using OhMyLockScreen.Services.Scene;
using Windows.Storage;

internal static class DesktopLifecycleTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> run)
    {
        await run("Preview always addresses its own window, even if another window shows the same scene", async () =>
        {
            SceneWindow.Created.Clear();
            using var windows = new DesktopWindows(new Windows.System.DispatcherQueue());
            var a = Guid.NewGuid();
            var b = Guid.NewGuid();
            await windows.ShowPreviewAsync(a, default);
            await windows.ShowAsync("display", b, default);
            var preview = SceneWindow.Created[0];
            var display = SceneWindow.Created[1];
            await windows.ShowPreviewAsync(b, default);
            await windows.ShowPreviewAsync(b, default);
            Check(SceneWindow.Created.Count == 2 && preview.History.SequenceEqual([a, b, b]));
            Check(display.History.SequenceEqual([b]));
            Check(await windows.GetPreviewSceneAsync(default) == b);
            Check(await windows.ShowPreviewAsync(Guid.Empty, default) != null && preview.SceneId == b);
            preview.Dispose();
            Check(!windows.Completion.IsCompleted && await windows.GetPreviewSceneAsync(default) == null);
            await windows.ShowPreviewAsync(a, default);
            Check(SceneWindow.Created.Count == 3 && display.SceneId == b);
            await windows.ClosePreviewHostAsync(default);
            Check(windows.Completion.IsCompletedSuccessfully && SceneWindow.Created.All(w => w.ClosedByHost));
        });

        await run("Desktop reads saved snapshots without creating backups or updating editor settings", async () =>
        {
            var root = ApplicationData.Current.LocalFolder.Path;
            var path = Path.Combine(root, "Settings.json");
            using var settings = new SettingsService(NullLogger<SettingsService>.Instance, path);
            await settings.LoadSettingsAsync();
            using var writer = new SceneService(settings, NullLogger<SceneService>.Instance, root);
            writer.Initialize();
            var a = writer.Create("Original");
            var backup = Path.Combine(writer.GetSceneDirectory(a.SceneId), "scene.json.bak");
            File.WriteAllText(backup, "unchanged");
            var before = File.ReadAllBytes(path);
            using var readerSettings = new SettingsService(NullLogger<SettingsService>.Instance, path) { ReadOnly = true };
            await readerSettings.LoadSettingsAsync();
            readerSettings.Settings.ActiveSceneId = a.SceneId;
            readerSettings.SaveSettings();
            using var reader = new SceneService(readerSettings, NullLogger<SceneService>.Instance, root);
            reader.Initialize();
            var first = reader.Load(a.SceneId);
            Check(File.ReadAllText(backup) == "unchanged" && before.SequenceEqual(File.ReadAllBytes(path)));
            a.Name = "Updated";
            writer.QueueSave(a);
            writer.FlushPending();
            Check(first.Name == "Original" && reader.Load(a.SceneId).Name == "Updated");
            try
            {
                reader.QueueSave(first);
                throw new Exception("The viewer saved changes.");
            }
            catch (InvalidOperationException) { }
        });

        await run("Only a cold start can apply pending plugin removals", () =>
        {
            var root = ApplicationData.Current.LocalFolder.Path;
            var catalog = new PluginCatalog(root);
            var plugin = Directory.CreateDirectory(Path.Combine(catalog.RootPath, "dev.example")).FullName;
            File.WriteAllText(Path.Combine(plugin, "manifest.yml"), """
                id: dev.example
                name: Example
                version: 1.0.0.0
                apiVersion: 1.0.0.0
                entranceAssembly: ui.dll
                """);
            File.WriteAllText(Path.Combine(plugin, "ui.dll"), "test");
            using var editor = catalog.JoinRuntime(false);
            catalog.SetUninstall("dev.example", true);
            using (var desktop = new PluginCatalog(root).JoinRuntime(true))
            {
                editor.Dispose();
                var reopened = new PluginCatalog(root);
                using var next = reopened.JoinRuntime(false);
                reopened.ReadPendingChanges();
                Check(reopened.Plugins.Single().IsUninstalling && Directory.Exists(plugin));
            }
            using var cold = new PluginCatalog(root).JoinRuntime(false);
            Check(!Directory.Exists(plugin));
            return Task.CompletedTask;
        });
    }

    private static void Check(bool value)
    {
        if (!value) throw new InvalidOperationException("Desktop lifecycle invariant failed.");
    }
}

namespace Windows.System
{
    internal sealed class DispatcherQueue
    {
        public bool TryEnqueue(Action operation)
        {
            operation();
            return true;
        }
    }
}

namespace OhMyLockScreen.Desktop
{
    internal sealed class SceneWindow : IDisposable
    {
        internal static List<SceneWindow> Created { get; } = [];
        internal List<Guid> History { get; } = [];
        internal Guid? SceneId => History.LastOrDefault();
        internal bool ClosedByHost { get; private set; }
        internal event Action? Closed;

        internal SceneWindow() => Created.Add(this);

        internal Task ShowAsync(Guid sceneId, CancellationToken token)
        {
            if (sceneId == Guid.Empty) throw new InvalidDataException();
            History.Add(sceneId);
            return Task.CompletedTask;
        }

        public void Dispose()
        {
            ClosedByHost = true;
            Closed?.Invoke();
        }
    }
}
