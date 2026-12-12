using OhMyLockScreen.Controls.Components;
using OhMyLockScreen.Models.Features.Layout;
using OhMyLockScreen.Models.Scene;
using OhMyLockScreen.Services.WebView;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Models.FeatureHost;
using OhMyLockScreen.Shared.Models.Scene;
using OhMyLockScreen.Shared.Models.WallpaperEngine;
using Windows.UI.Core;
using Windows.UI.Xaml;

namespace OhMyLockScreen.Services.Scene;

public sealed class WallpaperEngineImportService(SceneService scenes, IWallpaperEngineLibraryService library)
{
    public async Task ImportAsync(
        WallpaperEngineLibraryItem selected,
        bool addDefaultComponents,
        CoreDispatcher dispatcher,
        CancellationToken token,
        Func<Task>? onSaving = null)
    {
        using var result = await library.StageAsync(selected, token).ConfigureAwait(false);
        var item = result.Items.Single();
        if (item.Kind != selected.Kind
            || !string.Equals(item.ProjectDirectoryPath, selected.ProjectDirectoryPath, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("壁纸项目已更改，请重新扫描。");
        }

        var asset = Path.Combine(result.DirectoryPath, WallpaperEngineLibraryProtocol.AssetFile);
        if (item.Kind == WallpaperEngineContentKind.Web)
        {
            var inspection = WebPackageArchiveInspector.InspectFile(asset);
            var project = inspection.WallpaperEngineProject
                ?? throw new InvalidDataException("无法识别网页壁纸的入口文件。");
            item = item with { EntryFile = project.EntryFile };
        }

        if (onSaving != null)
        {
            await onSaving().ConfigureAwait(false);
        }

        var directory = Path.Combine(result.DirectoryPath, "scene");
        var blobId = await SceneBlobStorageService.StageFileAsync(directory, asset, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();

        // 默认场景包含 XAML 画刷，实例化和序列化必须回到发起导入的视图。
        void Save()
        {
            token.ThrowIfCancellationRequested();
            var scene = DefaultSceneFactory.Create(item.Name);
            if (!addDefaultComponents)
            {
                scene.Layers.Clear();
            }

            if (item.Description.Length > 0)
            {
                scene.Description = item.Description;
            }

            if (item.Author.Length > 0)
            {
                scene.Author = item.Author;
            }

            if (item.License.Length > 0)
            {
                scene.License = item.License;
            }

            if (item.Kind == WallpaperEngineContentKind.Video)
            {
                scene.Background.BlobId = blobId;
                scene.Background.Mode = BackgroundMode.Video;
                scene.Background.EnableSound = false;
            }
            else
            {
                AddWebLayer(scene, item, blobId);
            }

            scenes.CommitPreparedScene(directory, scene);
        }

        if (dispatcher.HasThreadAccess)
        {
            Save();
        }
        else if (!await dispatcher.TryRunAsync(CoreDispatcherPriority.Normal, () => Save()))
        {
            throw new OperationCanceledException(token);
        }
    }

    private static void AddWebLayer(SceneSettings scene, WallpaperEngineLibraryItem item, string packageBlobId)
    {
        var layer = new LayerSettings
        {
            Name = string.IsNullOrWhiteSpace(item.Name) ? "Wallpaper Engine" : item.Name,
            Kind = LayoutKind.Grid,
            IsVisible = true
        };
        var component = new ComponentSettings
        {
            Name = item.Name,
            Id = WebView2Component.Id,
            Settings = new WebView2ComponentSettings
            {
                SourceMode = WebView2SourceMode.LocalPackage,
                PackageBlobId = packageBlobId,
                PackageFileName = item.Name + ".zip",
                EntryFile = item.EntryFile,
                AllowInteraction = false,
                WallpaperEngineLifecycleMode = WallpaperEngineLifecycleMode.Screensaver
            }
        };
        component.Features.Add(new FeatureInfo
        {
            Id = "omls.features.layout.layout",
            Settings = new LayoutFeatureSettings
            {
                IsAutoWidth = true,
                IsAutoHeight = true,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                Margin = new Thickness(0)
            }
        });
        layer.Children.Add(component);
        scene.Layers.Insert(0, layer);
    }
}
