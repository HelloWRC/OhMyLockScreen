using Microsoft.Extensions.DependencyInjection;
using OhMyLockScreen.Controls.Components;
using OhMyLockScreen.Controls.Editor;
using OhMyLockScreen.Controls.Rules;
using OhMyLockScreen.Models.Features.Layout;
using OhMyLockScreen.Models.Features.Visibility;
using OhMyLockScreen.Models.Scene;
using OhMyLockScreen.Shared.Controls.Editing;
using OhMyLockScreen.Shared.Models.Scene;
using Windows.UI.Xaml.Controls;

internal static class PropertySearchTests
{
    internal static void Run(Action<string, Action> run)
    {
        run("Property search combines immutable custom registrations with user-facing metadata", () =>
        {
            var services = new ServiceCollection();
            services.AddSingleton<PropertySearchIndex>();
            PropertySearchEntry[] entries =
            [
                new(nameof(VideoComponentSettings.Stretch), "视频缩放", Keywords: "适应"),
                new("VideoFile", "视频文件", TargetKey: "Picker")
            ];
            services.AddPropertySearch<ProbeControl, VideoComponentSettings>(entries);
            services.AddPropertySearch<ProbeControl, object>(new PropertySearchEntry("Action", "独立操作"));
            entries[0] = new("Changed", "Changed after registration");
            var count = services.Count;
            try
            {
                services.AddPropertySearch<ProbeControl, VideoComponentSettings>(
                    new("Extra", "其他"), new("VideoFile", "重复标识"));
                throw new InvalidOperationException("A duplicate search key was accepted.");
            }
            catch (ArgumentException)
            {
                Check(services.Count == count, "Failed search registration modified the service collection.");
            }
            using var provider = services.BuildServiceProvider();
            var index = provider.GetRequiredService<PropertySearchIndex>();
            Check(index.GetEntries(typeof(ProbeControl), null).Single().Key == "Action",
                "A control without a settings model could not declare a search target.");
            var video = index.GetEntries(typeof(ProbeControl), typeof(VideoComponentSettings));
            var stretch = video.Single(item => item.Key == nameof(VideoComponentSettings.Stretch));
            Check(stretch is { Name: "视频缩放", Keywords: "适应", Description: "选择内容如何适应可用空间。" },
                "Supplementing a standard row lost its user-facing description.");
            Check(video.Single(item => item.Name == "视频文件").TargetKey == "Picker" &&
                  !video.Any(item => item.Key is "BlobId" or "FileName" or "Extra" or "Changed"),
                "Internal, stale or partially registered fields leaked into search.");
            var other = index.GetEntries(typeof(UserControl), typeof(VideoComponentSettings));
            Check(!other.Any(item => item.Key == "VideoFile") && other.Any(item => item.Name == "缩放模式"),
                "A custom registration leaked to another control.");
            var target = new UserControl();
            PropertySearch.SetKey(target, "Picker");
            Check(PropertySearch.GetKey(target) == "Picker", "The target marker was not attached.");
        });

        run("Built-in search entries preserve dedicated actions and prerequisite chains", () =>
        {
            var services = new ServiceCollection();
            InspectorSearchRegistrations.AddInspectorSearch(services);
            using var provider = services.BuildServiceProvider();
            var index = new PropertySearchIndex(provider.GetServices<PropertySearch.Registration>());
            var rules = index.GetEntries(typeof(HideByRulesSettingsControl), typeof(HideByRulesSettings));
            Check(rules.Single().Name == "编辑规则集", "The rules action was missing before adding the feature.");
            var layout = index.GetEntries(typeof(LayoutPanelSettingsControl), typeof(LayerSettings));
            Check(layout.Any(item => item.Name == "网格行") && layout.Any(item => item.Name == "网格列") &&
                  !layout.Any(item => item.Key is "Name" or "IsLocked" or "IsVisible"), "Incorrect layer search scope.");
            var web = index.GetEntries(typeof(WebView2SettingsControl), typeof(WebView2ComponentSettings));
            var file = web.Single(item => item.Name == "入口文件");
            var package = web.Single(item => item.Key == index.GetPrerequisite(file, null));
            Check(index.GetPrerequisite(package, null) == nameof(WebView2ComponentSettings.SourceMode),
                "A hidden entry file should lead to its package and then to the source selector.");
            var transform = index.GetEntries(typeof(TransformSettingsControl), typeof(Transform3DFeatureSettings));
            Check(transform.Single(item => item.Name == "水平翻转").Key == nameof(TransformSettingsBase.FlipHorizontal),
                "The 3D transform control lost its inherited custom entry.");
        });

        run("Search uses live base values and declaration defaults without constructing controls or models", () =>
        {
            var services = new ServiceCollection();
            services.AddPropertySearch<ProbeControl, LayerSettings>(
                new("Kind", "布局方式"), new("Rows", "网格行", Prerequisite: "Kind", Hint: "网格布局可用"));
            services.AddPropertySearch<ProbeControl, ProbeSettings>(new PropertySearchEntry("Open", "编辑规则集"));
            using var provider = services.BuildServiceProvider();
            var index = new PropertySearchIndex(provider.GetServices<PropertySearch.Registration>());
            var layer = index.GetEntries(typeof(ProbeControl), typeof(LayerSettings));
            var rows = layer.Single(item => item.Key == "Rows");
            Check(layer.Count == 2 && index.GetPrerequisite(rows, null) == "Kind" &&
                  index.GetHint(rows, null) == "网格布局可用", "Layer search must use the dedicated layout controls.");
            Check(index.GetEntries(typeof(ProbeControl), typeof(ProbeSettings)).Single().Name == "编辑规则集",
                "A dedicated non-managed control was not searchable.");
            var settings = new Parallax3DFeatureSettings();
            var strength = index.GetEntries(typeof(ProbeControl), settings.GetType()).Single(item => item.Key == "Strength");
            Check(index.GetHint(strength, null)?.Contains("覆盖视差强度") == true,
                "The default condition for an unadded feature was missing.");
            settings.SetTemporaryValue(ParallaxFeatureSettings.OverrideStrengthProperty, true);
            Check(index.GetPrerequisite(strength, settings) == "OverrideStrength", "Temporary state affected the hint.");
            settings.BaseValues.OverrideStrength = true;
            Check(index.GetHint(strength, settings) == null && index.GetPrerequisite(strength, settings) == null,
                "Changing the prerequisite left a stale hint.");
            var width = index.GetEntries(typeof(ProbeControl), typeof(LayoutFeatureSettings)).Single(item => item.Key == "Width");
            var layout = new LayoutFeatureSettings();
            Check(layout.BaseValues.IsAutoWidth && index.GetPrerequisite(width, layout) == null,
                "A disabled but visible input should still target the full row.");
        });
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class ProbeControl : UserControl
    {
        public ProbeControl() => throw new InvalidOperationException("Search created a control.");
    }

    private sealed class ProbeSettings
    {
        public ProbeSettings() => throw new InvalidOperationException("Search created a model.");
    }
}
