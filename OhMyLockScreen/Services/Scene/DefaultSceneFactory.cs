using OhMyLockScreen.Shared.Helpers;
using OhMyLockScreen.Shared.Extensions.Scene;
using OhMyLockScreen.Shared.Models.Scene;
using Windows.ApplicationModel;

namespace OhMyLockScreen.Services.Scene;

internal static class DefaultSceneFactory
{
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
