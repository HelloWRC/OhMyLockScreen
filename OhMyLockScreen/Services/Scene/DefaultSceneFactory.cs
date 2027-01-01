using OhMyLockScreen.Controls.Components;
using OhMyLockScreen.Core.Helpers;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Extensions.Scene;
using OhMyLockScreen.Shared.Models.Scene;
using Windows.ApplicationModel;
using Windows.UI.Xaml;

namespace OhMyLockScreen.Services.Scene;

internal static class DefaultSceneFactory
{
    // 仅供主屏读取失败时临时显示，不加载其他场景的媒体、位置或脚本。
    internal static SceneSettings CreateFallback()
    {
        var clock = new ComponentSettings
        {
            Id = ClockComponent.Id,
            Features = [.. new ClockDefaultFeaturesProvider().CreateDefaultFeatures()]
        };
        var layout = SceneLayoutEditing.GetLayout(clock, create: true)!;
        layout.HorizontalAlignment = HorizontalAlignment.Center;
        layout.VerticalAlignment = VerticalAlignment.Center;
        return new SceneSettings
        {
            Background = new BackgroundSettings { Mode = BackgroundMode.Image, ParallaxStrength = 0 },
            Layers = [new LayerSettings { Kind = LayoutKind.Grid, Children = [clock] }]
        };
    }

    internal static SceneSettings Create(string name, bool includeTemplateMetadata = false)
    {
        var path = Path.Combine(Package.Current.InstalledLocation.Path, "Assets", "DefaultScene.json");
        using var template = File.OpenRead(path);
        var scene = ConfigureFileHelper.LoadConfigUnWrapped<SceneSettings>(template);
        scene.RegenerateNodeIds();
        scene.Name = name;
        if (!includeTemplateMetadata)
        {
            scene.Description = string.Empty;
            scene.Author = string.Empty;
            scene.License = string.Empty;
            scene.PreviewImageBlobId = null;
        }

        return scene;
    }
}
