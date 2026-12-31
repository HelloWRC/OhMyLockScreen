using OhMyLockScreen.Models.Features.Appearance;
using OhMyLockScreen.Models.Features.Layout;
using OhMyLockScreen.Models.Scene;
using OhMyLockScreen.Shared.Controls.Editing;
using OhMyLockScreen.Shared.Controls.Scene;
using OhMyLockScreen.Shared.Models.FeatureHost;
using OhMyLockScreen.Shared.Models.Scene;
using OhMyLockScreen.Shared.Services.FeatureHost;
using OhMyLockScreen.ViewModels;
using Windows.UI.Xaml.Controls;

internal static class InspectorSearchTests
{
    internal static void Run(Action<string, Action> run)
    {
        run("Inspector distinguishes disabled inputs from missing features", () =>
        {
            var settings = new LayoutFeatureSettings();
            var feature = new FeatureInfo { Settings = settings };
            var component = new ComponentSettings { Features = [feature] };
            var search = new InspectorSearch(new PropertySearchIndex([]), new FeatureRegistryService([]), typeof(UserControl));
            using var section = new InspectorSection("布局", new UserControl(), component, settings, component, feature);
            var width = search.Find(component, [section], "宽度").First();
            Check(width.IsDisabled && !width.CanAdd && !width.HasHint, "Auto width did not preserve the disabled row.");
            settings.BaseValues.IsAutoWidth = false;
            Check(!search.Find(component, [section], "宽度").First().IsDisabled, "The width state was stale.");
        });

        run("Inspector searches the selected settings and eligible features without creating missing settings", () =>
        {
            var border = Register("border", typeof(BorderFeatureSettings), typeof(ComponentPresenter));
            var layerOnly = Register("layer", typeof(ShadowFeatureSettings), typeof(LayerPresenter));
            var containerOnly = Register("container", typeof(TransformFeatureSettings), typeof(ComponentPresenter), true);
            var shadow = Register("shadow", typeof(ShadowFeatureSettings), typeof(ComponentPresenter));
            var search = new InspectorSearch(new PropertySearchIndex([]),
                new FeatureRegistryService([border, layerOnly, containerOnly, shadow]), typeof(UserControl));
            var clock = new ComponentSettings { Settings = new ClockComponentSettings() };
            var disabled = new FeatureInfo { Id = shadow.Id, Settings = new ShadowFeatureSettings(), IsEnabled = false };
            clock.Features.Add(disabled);
            using var own = new InspectorSection("时钟", new UserControl(), clock, clock.Settings);
            using var effect = new InspectorSection("阴影", new UserControl(), clock, disabled.Settings, clock, disabled);
            InspectorSection[] sections = [own, effect];
            disabled.SetTemporaryValue(FeatureInfo.IsEnabledProperty, true);

            var colors = search.Find(clock, sections, " 颜色 ");
            Check(colors.Length == 2 && colors[0].Entry.Key == "Color" && colors[0].IsDisabled && !colors[0].CanAdd &&
                colors[1].Available == border && colors[1].Detail.Match == "颜色", "Name, description or feature state mismatch.");
            Check(search.Find(clock, sections, "柔和").Single().Entry.Key == "BlurRadius", "Missing description match.");
            Check(search.Find(clock, sections, "时区").First() is { HasHint: true, Entry.Key: "TimeZoneId" },
                "Hidden clock setting was not indexed with its condition.");
            Check(search.Find(clock, sections, " ").Length == 0 && !effect.IsExpanded && clock.Features.Count == 1,
                "Searching had side effects.");
            Check(search.Find(new LayerSettings(), sections, "时区").Length == 0, "Stale settings remained searchable.");
            Check(search.AvailableFeatures(new LayerSettings()).Single() == layerOnly &&
                search.AddFeature(clock, layerOnly) == null && search.AddFeature(clock, containerOnly) == null,
                "Feature applicability diverged from the inspector menu.");
            var added = search.AddFeature(clock, border);
            Check(added?.Settings is BorderFeatureSettings && search.AddFeature(clock, border) == null &&
                clock.Features.Count == 2 && !disabled.BaseValues.IsEnabled, "Added twice or changed another feature.");
            using var fresh = new InspectorSection("边框", new UserControl(), clock, added!.Settings, clock, added);
            var existing = search.Find(clock, [own, effect, fresh], "边框画刷").Single();
            Check(existing.Feature == added && !existing.CanAdd && !existing.IsDisabled, "The add marker survived creation.");
            var container = new ComponentSettings { Settings = new ContainerComponentSettings() };
            var axes = search.Find(container, [], "x");
            Check(axes.Any(item => item.Entry.Key == "TranslateX") && axes.Any(item => item.Entry.Key == "ScaleX"),
                "Same-name entries were merged or container features were excluded.");
        });
    }

    private static FeatureRegisterInfo Register(string id, Type settings, Type target, bool container = false) =>
        new(id, id, "", typeof(object), target, settings, typeof(UserControl)) { RequiresContainer = container };

    private static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }
}
