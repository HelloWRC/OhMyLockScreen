using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace OhMyLockScreen.Core.Plugins;

public static class PluginLoader
{
    public static void Initialize(HostBuilderContext context, IServiceCollection services,
        IEnumerable<PluginInfo> plugins, string configRoot, bool futariNo,
        Action<Assembly, PluginInfo>? beforeInitialize = null, Action<Assembly>? rollback = null,
        Action<Assembly>? afterInitialize = null, ILogger? logger = null)
    {
        var candidates = new Dictionary<string, PluginInfo>(StringComparer.Ordinal);
        foreach (var group in plugins.Where(p => p.IsEnabled && p.Error == null &&
                     (!futariNo || !string.IsNullOrEmpty(p.Manifest.FutarinoAssemblyEntrance)))
                     .GroupBy(p => p.Manifest.Id))
        {
            if (group.Count() == 1)
            {
                candidates.Add(group.Key, group.First());
                continue;
            }
            logger?.LogWarning("跳过标识重复的插件 {PluginId}", PluginManifest.LogId(group.Key));
            foreach (var duplicate in group)
            {
                duplicate.Error = "插件标识重复。";
            }
        }

        var loaded = new Dictionary<string, PluginLoadContext>(StringComparer.Ordinal);
        var visiting = new HashSet<string>(StringComparer.Ordinal);
        foreach (var plugin in candidates.Values)
        {
            Visit(plugin);
        }
        if (candidates.Count != 0)
        {
            logger?.LogInformation("插件加载完成，成功 {Loaded}/{Total}，加载顺序：{LoadOrder}",
                loaded.Count, candidates.Count, string.Join(" → ", loaded.Keys.Select(PluginManifest.LogId)));
        }

        void Visit(PluginInfo plugin)
        {
            var manifest = plugin.Manifest;
            if (plugin.Error != null || loaded.ContainsKey(manifest.Id))
            {
                return;
            }
            var stage = "解析依赖";
            string? dependencyId = null;
            visiting.Add(manifest.Id);
            try
            {
                List<PluginLoadContext> dependencies = [];
                foreach (var required in manifest.Dependencies)
                {
                    dependencyId = required.Id;
                    if (!candidates.TryGetValue(required.Id, out var target) ||
                        !string.IsNullOrEmpty(required.Version) &&
                        Version.Parse(target.Manifest.Version) < Version.Parse(required.Version))
                    {
                        if (required.IsRequired)
                        {
                            stage = target == null ? "缺少依赖" : "依赖版本不兼容";
                            throw new InvalidDataException($"缺少兼容的依赖插件 {required.Id} {required.Version}。");
                        }
                        continue;
                    }

                    if (visiting.Contains(required.Id))
                    {
                        stage = "循环依赖";
                        throw new InvalidDataException($"检测到循环依赖 {required.Id}。");
                    }
                    Visit(target);
                    if (loaded.TryGetValue(required.Id, out var dependency))
                    {
                        dependencies.Add(dependency);
                    }
                    else if (required.IsRequired)
                    {
                        stage = "依赖加载失败";
                        throw new InvalidDataException($"依赖插件 {required.Id} 加载失败。");
                    }
                }

                dependencyId = null;
                stage = "加载程序集";
                logger?.LogDebug("正在加载插件 {PluginId}，宿主 {Host}", PluginManifest.LogId(manifest.Id),
                    futariNo ? "FutariNo" : "UWP");
                var path = PluginFiles.Resolve(plugin.DirectoryPath,
                    futariNo ? manifest.FutarinoAssemblyEntrance : manifest.EntranceAssembly);
                var alc = new PluginLoadContext(plugin, path, dependencies);
                var assembly = alc.LoadManaged(path);
                try
                {
                    stage = "注册资源";
                    beforeInitialize?.Invoke(assembly, plugin);
                    stage = "创建入口";
                    var type = assembly.ExportedTypes.SingleOrDefault(t => !t.IsAbstract &&
                        !t.ContainsGenericParameters && typeof(PluginBase).IsAssignableFrom(t))
                        ?? throw new InvalidDataException("入口程序集需要一个公开的 PluginBase 子类。");
                    var entry = (PluginBase)Activator.CreateInstance(type)!;
                    entry.Info = plugin;
                    entry.PluginConfigFolder = PluginFiles.Resolve(configRoot, manifest.Id);
                    Directory.CreateDirectory(entry.PluginConfigFolder);

                    // 插件初始化失败时丢弃本次新增的服务，避免残留半套注册。
                    IServiceCollection registrations = new ServiceCollection();
                    foreach (var descriptor in services)
                    {
                        registrations.Add(descriptor);
                    }
                    context.Properties[typeof(PluginInfo)] = plugin;
                    stage = "注册服务";
                    entry.Initialize(context, registrations);
                    if (!registrations.Take(services.Count).SequenceEqual(services))
                    {
                        throw new InvalidOperationException("插件不能移除或替换已有服务。");
                    }
                    stage = "完成注册";
                    afterInitialize?.Invoke(assembly);
                    var start = services.Count;
                    for (var index = start; index < registrations.Count; index++)
                    {
                        services.Add(registrations[index]);
                    }
                    plugin.Instance = entry;
                    plugin.IsLoaded = true;
                    loaded.Add(manifest.Id, alc);
                }
                catch
                {
                    rollback?.Invoke(assembly);
                    throw;
                }
            }
            catch (Exception error)
            {
                plugin.Error = error.GetBaseException().Message;
                if (dependencyId != null)
                {
                    logger?.LogError("插件 {PluginId} 加载失败，原因 {Reason}，依赖 {DependencyId}",
                        PluginManifest.LogId(manifest.Id), stage, PluginManifest.LogId(dependencyId));
                }
                else
                {
                    logger?.LogError("插件 {PluginId} 加载失败，阶段 {Stage}，异常类型 {ErrorType}",
                        PluginManifest.LogId(manifest.Id), stage, error.GetBaseException().GetType().Name);
                }
            }
            finally
            {
                context.Properties.Remove(typeof(PluginInfo));
                visiting.Remove(manifest.Id);
            }
        }
    }
}
