using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OhMyLockScreen.Shared.Abstractions.Controls;
using OhMyLockScreen.Shared.Abstractions.FeatureHost;
using OhMyLockScreen.Shared.Abstractions.Services.FeatureHost;
using OhMyLockScreen.Shared.Models.FeatureHost;
using OhMyLockScreen.Shared.Services.FeatureHost;

namespace OhMyLockScreen.Services.FeatureHost;

public sealed class FeatureService(
    FeatureRegistryService registry,
    IServiceProvider services,
    ILogger<FeatureService> logger) : IFeatureService
{
    public FeatureBase? CreateFeature(FeatureInfo settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var info = Find(settings.Id);
        if (info == null || settings.HasMissingSettings)
        {
            return null;
        }

        // 临时启用复用已有配置，但缺失或不匹配时只为此次挂载创建默认设置。
        if (settings.IsTemporarilyEnabled)
        {
            settings = new FeatureInfo { Id = settings.Id, Settings = settings.Settings };
        }

        var clientSettings = info.ClientSettingsType != null ? settings.GetSettingsOrCreate(info.ClientSettingsType) : null;
        // 根容器会一直持有从中解析的 IDisposable 瞬态实例。挂载方负责释放特性，依赖仍由容器提供。
        var feature = (FeatureBase)ActivatorUtilities.CreateInstance(services, info.FeatureType);
        try
        {
            feature.SetSettings(clientSettings);
            settings.Settings = clientSettings;
            return feature;
        }
        catch
        {
            feature.Dispose();
            throw;
        }
    }

    public FeatureSettingsControlBase? CreateSettingsControl(FeatureInfo settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var info = Find(settings.Id);
        if (info?.SettingsType == null || settings.HasMissingSettings)
        {
            return null;
        }

        var clientSettings = info.ClientSettingsType != null ? settings.GetSettingsOrCreate(info.ClientSettingsType) : null;
        var control = (FeatureSettingsControlBase)services.GetRequiredService(info.SettingsType);
        control.SetSettings(clientSettings);
        control.DataContext = clientSettings;
        settings.Settings = clientSettings;
        return control;
    }

    private FeatureRegisterInfo? Find(string id)
    {
        var info = registry.Find(id);
        if (info == null)
        {
            logger.LogWarning("未注册特性：{FeatureId}", id);
        }

        return info;
    }
}
