namespace OhMyLockScreen.Core.Plugins;

// SDK 打包和两个宿主的加载器必须对共享类型使用同一份程序集。
internal static class PluginAssemblyPolicy
{
    private static readonly HashSet<string> SharedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "OhMyLockScreen", "OhMyLockScreen.Core", "OhMyLockScreen.Shared", "OhMyLockScreen.VideoSurface",
        "OhMyLockScreen.PluginXamlBridge", "WinRT.Runtime", "Microsoft.Windows.SDK.NET", "Microsoft.Windows.UI.Xaml",
        "Microsoft.UI.Xaml", "Microsoft.UI.Xaml.Projection", "Microsoft.Graphics.Canvas", "Microsoft.Graphics.Canvas.Interop",
        "Microsoft.Web.WebView2.Core", "Microsoft.Web.WebView2.Core.Projection",
        "StreamJsonRpc", "PolyType", "System.Reactive", "ReactiveUI", "DynamicData", "FluentIcons.Uwp", "FluentIcons.Common",
        "ModelContextProtocol.Core", "Microsoft.Extensions.AI.Abstractions"
    };

    internal static bool IsShared(string name)
    {
        if (SharedNames.Contains(name)) return true;

        // 宿主只提供 AI 抽象。调用中间件和模型提供程序由 Agent 插件携带。
        if (name.Equals("Microsoft.Extensions.AI", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("Microsoft.Extensions.AI.", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return name.StartsWith("Microsoft.Extensions.", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("CommunityToolkit.", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("ReactiveUI.", StringComparison.OrdinalIgnoreCase);
    }
}
