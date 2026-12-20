using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace OhMyLockScreen.Core.Plugins;

public abstract class PluginBase
{
    public PluginInfo Info { get; internal set; } = null!;
    public string PluginConfigFolder { get; internal set; } = null!;

    public abstract void Initialize(HostBuilderContext context, IServiceCollection services);
}

public sealed class PluginInfo(PluginManifest manifest, string directoryPath)
{
    public PluginManifest Manifest { get; } = manifest;
    public string DirectoryPath { get; } = directoryPath;
    public bool IsEnabled { get; internal set; } = true;
    public bool IsUninstalling { get; internal set; }
    public bool IsLoaded { get; internal set; }
    public bool RestartRequired { get; internal set; }
    public string? Error { get; internal set; }
    public PluginBase? Instance { get; internal set; }
}

public static class PluginHostExtensions
{
    public static PluginInfo GetPluginInfo(this HostBuilderContext context) =>
        context.Properties.TryGetValue(typeof(PluginInfo), out var info) && info is PluginInfo plugin
            ? plugin
            : throw new InvalidOperationException("当前不在插件初始化阶段。");
}
