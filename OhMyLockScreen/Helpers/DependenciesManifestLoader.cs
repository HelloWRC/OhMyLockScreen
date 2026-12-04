using System.Text.Json;
using OhMyLockScreen.Models;
using Windows.ApplicationModel;

namespace OhMyLockScreen.Helpers;

internal static class DependenciesManifestLoader
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    internal static IReadOnlyList<NuGetLicenseInfo> LoadInstalled()
    {
        var path = Path.Combine(Package.Current.InstalledLocation.Path, "Assets", "dependencies.g.json");
        return LoadFromFile(path);
    }

    internal static IReadOnlyList<NuGetLicenseInfo> LoadFromFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return [];
        }

        try
        {
            using var stream = File.OpenRead(path);
            return LoadFromStream(stream);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    internal static IReadOnlyList<NuGetLicenseInfo> LoadFromStream(Stream stream)
    {
        var items = JsonSerializer.Deserialize<List<NuGetLicenseInfo>>(stream, SerializerOptions);
        if (items is null || items.Count == 0)
        {
            return [];
        }

        return items
            .Where(item => !string.IsNullOrWhiteSpace(item.PackageId))
            .ToList();
    }
}
