using System.Reflection;
using System.Runtime.Loader;
using Microsoft.Extensions.Logging;
using OhMyLockScreen.Core;
using OhMyLockScreen.Core.Plugins;
using OhMyLockScreen.PluginXamlBridge;
using Windows.ApplicationModel.Resources.Core;
using Windows.Storage;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Markup;

namespace OhMyLockScreen.Services.Plugins;

internal static class PluginXamlResources
{
    private sealed record Registration(string PluginId, Assembly Assembly, StorageFile? Pri, Uri? Theme, IXamlMetadataProvider? Provider);

    // 注册发生在单次宿主启动期间。多个视图及 WinRT 的程序集回查只读取已发布的快照。
    private static volatile Registration[] _registrations = [];

    static PluginXamlResources()
    {
        AssemblyLoadContext.Default.Resolving += (_, requested) =>
            _registrations.FirstOrDefault(item => item.Assembly.FullName == requested.FullName)?.Assembly;
    }

    internal static void Register(string pluginId, string directory, Assembly assembly, ILogger logger)
    {
        var name = assembly.GetName().Name!;
        if (_registrations.Any(item => string.Equals(item.Assembly.GetName().Name, name, StringComparison.OrdinalIgnoreCase))
            || AssemblyLoadContext.Default.Assemblies.Any(item => string.Equals(item.GetName().Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidDataException($"插件入口程序集名称冲突。{name}");
        }

        var providerType = assembly.ExportedTypes.SingleOrDefault(type =>
            typeof(IXamlMetadataProvider).IsAssignableFrom(type) && !type.IsAbstract);
        var path = PluginFiles.Resolve(directory, name + ".pri");
        if (providerType != null && !File.Exists(path))
        {
            throw new FileNotFoundException("未找到插件的 XAML 资源索引。", path);
        }

        StorageFile? pri = null;
        Uri? theme = null;
        try
        {
            if (File.Exists(path))
            {
                var manager = ResourceManager.Current;
                if (manager.AllResourceMaps.ContainsKey(pluginId))
                {
                    throw new InvalidDataException($"插件的资源映射名称已被占用。{pluginId}");
                }

                // 同步的服务注册阶段不能在 UI 线程等待派发到该线程的 WinRT 回调。
                var file = Task.Run(async () => await StorageFile.GetFileFromPathAsync(path)).GetAwaiter().GetResult();
                manager.LoadPriFiles(new IStorageFile[] { file });
                pri = file;
                if (!manager.AllResourceMaps.TryGetValue(pluginId, out var map))
                {
                    throw new InvalidDataException($"插件资源映射与清单不一致。{pluginId}");
                }

                if (map.ContainsKey($"Files/{name}/Themes/Generic.xbf"))
                {
                    theme = new Uri($"ms-appx://{pluginId}/{name}/Themes/Generic.xaml");
                }
            }

            var provider = providerType == null ? null : (IXamlMetadataProvider)Activator.CreateInstance(providerType)!;
            Publish([.. _registrations, new Registration(pluginId, assembly, pri, theme, provider)]);
            logger.LogDebug("插件 {PluginId} 的 XAML 资源已注册，独立 PRI {HasPri}，元数据 {HasMetadata}，默认样式 {HasTheme}",
                PluginManifest.LogId(pluginId), pri != null, provider != null, theme != null);
        }
        catch
        {
            if (pri != null)
            {
                Unload(pri, pluginId, logger);
            }
            throw;
        }
    }

    internal static void Unregister(Assembly assembly, ILogger logger)
    {
        if (_registrations.FirstOrDefault(item => item.Assembly == assembly) is not { } current)
        {
            return;
        }

        Publish(_registrations.Where(item => item != current).ToArray());
        if (current.Pri != null)
        {
            Unload(current.Pri, current.PluginId, logger);
        }
    }

    private static void Unload(StorageFile pri, string pluginId, ILogger logger)
    {
        try
        {
            ResourceManager.Current.UnloadPriFiles(new IStorageFile[] { pri });
        }
        catch (Exception exception)
        {
            logger.LogWarning("回滚插件 {PluginId} 的 PRI 失败，异常类型 {ErrorType}",
                PluginManifest.LogId(pluginId), exception.GetType().Name);
        }
    }

    private static void Publish(Registration[] registrations)
    {
        _registrations = registrations;
        PluginMetadataProvider.Providers = registrations.Select(item => item.Provider)
            .OfType<IXamlMetadataProvider>().ToArray();
    }

    internal static void AttachToView(FrameworkElement root)
    {
        foreach (var registration in _registrations)
        {
            if (registration.Theme is not { } source)
            {
                continue;
            }

            try
            {
                var dictionaries = root.Resources.MergedDictionaries;
                if (!dictionaries.Any(dictionary => dictionary.Source == source))
                {
                    dictionaries.Add(new ResourceDictionary { Source = source });
                }
            }
            catch (Exception exception)
            {
                IAppHost.TryGetService<ILogger<App>>()?.LogWarning("无法加载插件 {PluginId} 的默认样式，异常类型 {ErrorType}",
                    PluginManifest.LogId(registration.PluginId), exception.GetType().Name);
            }
        }
    }
}
