using System.Reflection;
using FluentIcons.Common;
using Microsoft.Extensions.Logging;
using OhMyLockScreen.Shared.Abstractions.Controls;
using OhMyLockScreen.Shared.Attributes;
using OhMyLockScreen.Shared.Enums.SettingsPages;
using Windows.UI.Xaml;

namespace OhMyLockScreen.Views.SettingsPages
{
    [SettingsPageInfo("plugins", "插件", Icon.Settings, SettingsPageCategory.Internal)]
    [FullWidthPage]
    public sealed class PluginsSettingsPage : SettingsPageBase
    {
        internal bool TryCloseDetails() => false;
    }
}

namespace OhMyLockScreen.Services.Plugins
{
    internal static class PluginXamlResources
    {
        internal static void Register(string pluginId, string directory, Assembly assembly, ILogger logger) { }
        internal static void Unregister(Assembly assembly, ILogger logger) { }
        internal static void AttachToView(FrameworkElement root) { }
    }

    internal sealed class PluginMarketService
    {
        public void NotifyDesktopActivated(Window window) { }
    }
}
