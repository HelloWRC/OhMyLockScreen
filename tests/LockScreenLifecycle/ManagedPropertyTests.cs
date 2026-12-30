using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using OhMyLockScreen.Core.Helpers;
using OhMyLockScreen.Core.Helpers.Serialization;
using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Models.Features.Appearance;
using OhMyLockScreen.Models.Features.Layout;
using OhMyLockScreen.Models.Scene;
using OhMyLockScreen.Services.Scripting;
using OhMyLockScreen.Shared.Abstractions.Models.FeatureHost;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Attributes.Schema;
using OhMyLockScreen.Shared.Models.FeatureHost;
using OhMyLockScreen.Shared.Models.Scene;
using OhMyLockScreen.ViewModels;

internal static class ManagedPropertyTests
{
    public static void Run(Action<string, Action> run)
    {
        run("Managed properties cover all built-in editable values including inherited properties", CheckCoverage);
        run("The temporary input editor round-trips built-in defaults without editing them", CheckTemporaryInput);
        run("Temporary opacity updates notify the renderer independently of editing and persistence", CheckNotifications);
        run("Equal, null and simultaneous overrides remain distinct from clearing a value", CheckOverrides);
        run("Scene snapshots and MCP retain only the latest base value across type discovery", CheckSerialization);
        run("Dependent properties update the view without marking temporary values dirty", CheckDependencies);
        run("Wallpaper property edits cannot copy temporary keys into the configuration", CheckDictionaries);
    }

    private static IEnumerable<Type> SettingsTypes() =>
        typeof(OpacityFeatureSettings).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && t.Namespace?.StartsWith("OhMyLockScreen.Models.", StringComparison.Ordinal) == true
                && (typeof(IComponentSettings).IsAssignableFrom(t) || typeof(IFeatureSettings).IsAssignableFrom(t)))
            .Concat([typeof(ComponentSettings), typeof(LayerSettings), typeof(FeatureInfo), typeof(GridElement)]);

    private static void CheckTemporaryInput()
    {
        foreach (var type in SettingsTypes())
        {
            if (Activator.CreateInstance(type) is not IManagedObject owner) continue;
            foreach (var property in ManagedProperty.GetRegistered(type).Values)
            {
                var before = property.GetBaseValue(owner);
                var row = new ManagedPropertyRow(owner, property);
                row.BeginEdit();
                row.UseNull = before == null;
                row.ApplyTemporary();
                Check(row.HasTemporaryValue && row.TemporaryError.Length == 0 &&
                      row.BaseValue == row.EffectiveValue && Equals(property.GetBaseValue(owner), before),
                    $"Failed to round-trip {type.Name}.{property.Name}: {row.TemporaryInput} {row.TemporaryError}");
                row.ClearTemporary();
                Check(!owner.HasTemporaryValues, $"Failed to clear {type.Name}.{property.Name}");
            }
        }
    }

    private static void CheckCoverage()
    {
        var descriptors = new HashSet<ManagedProperty>();
        foreach (var type in SettingsTypes())
        {
            var registered = ManagedProperty.GetRegistered(type);
            var expected = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.SetMethod?.IsPublic == true && p.GetCustomAttribute<JsonIgnoreAttribute>()?.Condition != JsonIgnoreCondition.Always)
                .Where(p => p.Name is not ("Id" or "NodeId" or "Children" or "Features" or "Rows" or "Columns" or "Settings" or "Ruleset"))
                .ToArray();
            foreach (var property in expected)
            {
                var descriptor = registered[property.Name];
                Check(descriptor.OwnerType == property.DeclaringType && descriptor.ValueType == property.PropertyType,
                    $"Descriptor mismatch for {type.Name}.{property.Name}");
                descriptors.Add(descriptor);
            }
            Check(registered.Count == expected.Length, $"Unexpected managed property on {type.Name}");
        }

        Check(descriptors.Count >= 171, $"Only {descriptors.Count} built-in properties were discovered.");
        Check(OpacityFeatureSettings.OpacityProperty.PropertyInfo.GetCustomAttribute<SchemaAnnotationAttribute>()?.Maximum == 1,
            "Schema metadata was lost.");
        Check(new LayerSettings().Spacing == 8 && new ContainerComponentSettings().Spacing == 10 &&
              double.IsPositiveInfinity(new GridElement().MaxValue), "Model-specific defaults changed.");
        var projection = new Transform3DFeatureSettings();
        TransformSettingsBase transform = projection;
        Check(ReferenceEquals(transform.BaseValues, projection.BaseValues), "Inherited views must share one instance.");
        Check(ManagedProperty.GetRegistered(typeof(MediaProgressComponentSettings))["HideWhenNoMedia"] == MediaSettingsBase.HideWhenNoMediaProperty,
            "A derived type with no declarations lost inherited metadata.");
    }

    private static void CheckNotifications()
    {
        var model = new OpacityFeatureSettings { Opacity = 0.8 };
        var key = OpacityFeatureSettings.OpacityProperty;
        var effective = new List<double>();
        var panel = new List<double>();
        var edits = new List<BaseValueChangedEventArgs>();
        model.PropertyChanged += (_, _) => effective.Add(model.Opacity);
        model.BaseValues.PropertyChanged += (_, _) => panel.Add(model.BaseValues.Opacity);
        model.BaseValueChanged += (_, e) => edits.Add(e);
        using var vm = new OpacitySettingsViewModel(model);
        vm.Attach();
        var saves = 0;
        var redraws = 0;
        using var graph = new ObservableSettingsGraph(model, (_, _, _) => saves++, (_, _) => redraws++);
        model.SetTemporaryValue(key, 0.3);
        model.SetTemporaryValue(key, 0.3);
        Check(model.Opacity == 0.3 && vm.OpacityPercent == 80 && saves == 0, "Override leaked into editing.");
        vm.OpacityPercent = 60;
        model.Opacity = 0.6;
        Check(vm.Opacity == 0.6 && model.Opacity == 0.3 && saves == 1, "Editing during an override failed.");
        model.ClearTemporaryValue(key);
        model.ClearTemporaryValue(key);
        Check(effective.SequenceEqual([0.3, 0.6]) && panel.SequenceEqual([0.6]) && redraws == 2 && saves == 1,
            "Effective and base changes were duplicated or lost.");
        Check(edits is [{ Property: var property, OldValue: 0.8, NewValue: 0.6 }] && property == key,
            "The change did not carry the edited property and both base values.");
        model.SetTemporaryValue(key, -2);
        model.Opacity = 2;
        Check(model.Opacity == 0 && model.BaseValues.Opacity == 1, "Both writes must be normalized.");
    }

    private static void CheckOverrides()
    {
        var model = new StrokeFeatureSettings();
        var other = new StrokeFeatureSettings();
        var original = model.StrokeBrush;
        Check(original != null && !ReferenceEquals(original, other.StrokeBrush), "Shared default brush.");
        model.SetTemporaryValue(StrokeFeatureSettings.StrokeBrushProperty, null);
        model.SetTemporaryValue(StrokeFeatureSettings.ThicknessProperty, model.Thickness);
        model.Thickness = 7;
        Check(model.StrokeBrush == null && model.BaseValues.StrokeBrush == original &&
              model.Thickness == StrokeFeatureSettings.DefaultThickness, "Equal or null override lost.");
        model.ClearTemporaryValue(StrokeFeatureSettings.StrokeBrushProperty);
        Check(model.StrokeBrush == original && model.HasTemporaryValues, "Cleared another override.");
        model.ClearTemporaryValue(StrokeFeatureSettings.ThicknessProperty);
        Check(!model.HasTemporaryValues && model.Thickness == 7 && other.Thickness == StrokeFeatureSettings.DefaultThickness,
            "Overrides leaked between instances.");
    }

    private static void CheckSerialization()
    {
        var opacity = new OpacityFeatureSettings { Opacity = 0.8 };
        var layer = new LayerSettings { Features = [new FeatureInfo { Id = "omls.features.appearance.opacity", Settings = opacity }] };
        var scene = new SceneSettings { Layers = [layer] };
        opacity.SetTemporaryValue(OpacityFeatureSettings.OpacityProperty, 0.3);
        layer.Name = "Renamed";
        using var stream = new MemoryStream();
        ConfigureFileHelper.SaveConfig(stream, scene, writeIndented: true);
        stream.Position = 0;
        var saved = ConfigureFileHelper.LoadConfigUnWrapped<SceneSettings>(stream);
        Check(saved.Layers.Single().Features.Single().GetSettings<OpacityFeatureSettings>().Opacity == 0.8, "Saved a transient frame.");
        opacity.BaseValues.Opacity = 0.6;
        AutoJsonPolymorphicRegistrationHelper.DiscoverAndRegisterForAssembly(typeof(OpacityFeatureSettings).Assembly);
        var copy = ConfigureFileHelper.CopyObject(layer);
        var copied = copy.Features.Single().GetSettings<OpacityFeatureSettings>();
        Check(copied.Opacity == 0.6 && !copied.HasTemporaryValues && copy.NodeId == layer.NodeId && opacity.Opacity == 0.3,
            "Snapshot did not isolate the latest edit.");
        foreach (var pretty in new[] { false, true })
        {
            var options = McpJsonOptionsFactory.GetOptions(pretty);
            var json = JsonSerializer.SerializeToElement(layer.Features.Single(), options).GetProperty("Settings");
            Check(json.GetProperty("$type").GetString() == "omls.features.appearance.opacity" &&
                  json.GetProperty("Opacity").GetDouble() == 0.6 && !json.TryGetProperty("BaseValues", out _) &&
                  !json.TryGetProperty("HasTemporaryValues", out _), "MCP JSON exposed temporary state.");
            var transform = new Transform3DFeatureSettings();
            transform.SetTemporaryValue(TransformSettingsBase.TranslateXProperty, 35);
            Check(!JsonSerializer.SerializeToElement(transform, options).TryGetProperty("TranslateX", out _),
                "WhenWritingDefault used an effective value.");
        }
    }

    private static void CheckDependencies()
    {
        var clock = new ClockComponentSettings();
        var saves = 0;
        var changes = new List<string?>();
        using var graph = new ObservableSettingsGraph(clock, (_, _, _) => saves++);
        clock.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        clock.SetTemporaryValue(ClockComponentSettings.ShowHoursProperty, false);
        Check(changes.Contains(nameof(clock.ShowMinuteSeparator)) && !clock.ShowMinuteSeparator && saves == 0,
            "Dependent temporary value triggered persistence or did not notify.");
        clock.ShowMinutes = false;
        Check(saves == 1, "One edit caused multiple saves.");
        graph.Dispose();
        clock.ShowMinutes = true;
        Check(saves == 1, "Disposed graph still listens for base changes.");
    }

    private static void CheckDictionaries()
    {
        var model = new WebView2ComponentSettings();
        model.SetTemporaryValue(WebView2ComponentSettings.WallpaperEnginePropertiesProperty,
            new Dictionary<string, JsonElement> { ["temporary"] = JsonSerializer.SerializeToElement(42) });
        model.SetWallpaperEngineProperty("edited", JsonSerializer.SerializeToElement(1));
        Check(model.WallpaperEngineProperties!.Keys.SequenceEqual(["temporary"]) &&
              model.BaseValues.WallpaperEngineProperties!.Keys.SequenceEqual(["edited"]), "Mixed temporary and edited dictionaries.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
