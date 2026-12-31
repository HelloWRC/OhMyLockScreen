using System.Text.Json;
using Jint;
using Microsoft.Extensions.Logging.Abstractions;
using OhMyLockScreen.Core.Attributes.Serialization;
using OhMyLockScreen.Core.Helpers;
using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Models.Features.Appearance;
using OhMyLockScreen.Services.Rules;
using OhMyLockScreen.Services.Scripting;
using OhMyLockScreen.Shared.Abstractions.Models.FeatureHost;
using OhMyLockScreen.Shared.Abstractions.Models.Ruleset;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Models;
using OhMyLockScreen.Shared.Models.FeatureHost;
using OhMyLockScreen.Shared.Models.Ruleset;
using OhMyLockScreen.Shared.Models.Scene;
using OhMyLockScreen.Shared.Models.Scripting;

[AutoJsonTypeName("test.driver.rule")]
internal sealed partial class DriverRuleSettings : ManagedObject, IRuleSettings
{
    [ManagedProperty]
    public partial int Limit { get; set; }
}

internal static class JsDriverSerializationTests
{
    public static void RoundTrip()
    {
        var options = McpJsonOptionsFactory.GetOptions();
        var driver = new JsDriverDefinition { Script = "return () => 0.1;" };
        var strict = new DriverModel { Sample = new(0.7, 2) };
        strict.SetJsDriver(DriverModel.SampleProperty, driver);
        strict.SetTemporaryValue(DriverModel.SampleProperty, new DriverSample(0.1, 1));
        Check(ConfigureFileHelper.CopyObject<IComponentSettings>(strict) is DriverModel strictCopy &&
              strictCopy.Sample == strict.BaseValues.Sample && !strictCopy.HasTemporaryValues &&
              strictCopy.GetJsDriver(DriverModel.SampleProperty) == driver, "Interface copy lost the base value or driver.");

        var extra = new ExtendedDriverSettings();
        extra.Extra["other"] = JsonSerializer.SerializeToElement(42);
        extra.SetJsDriver(ExtendedDriverSettings.SpeedProperty, driver);
        Check(ConfigureFileHelper.CopyObject<IComponentSettings>(extra) is ExtendedDriverSettings extraCopy &&
              extraCopy.Extra.Count == 1 && extraCopy.Extra["other"].GetInt32() == 42 &&
              extraCopy.GetJsDriver(ExtendedDriverSettings.SpeedProperty) == driver, "Host metadata leaked into extension data.");

        var rule = new DriverRuleSettings { Limit = 5 };
        rule.SetJsDriver(DriverRuleSettings.LimitProperty, driver);
        Check(ConfigureFileHelper.CopyObject<IRuleSettings>(rule) is DriverRuleSettings { Limit: 5 } ruleCopy &&
              ruleCopy.GetJsDriver(DriverRuleSettings.LimitProperty) == driver, "Rule interface copy dropped the driver.");
        var legacy = JsonSerializer.Deserialize<Rule>("""
            {"Id":"test.driver.rule","Settings":{"Limit":8,"$jsDrivers":{"Limit":{"enabled":false}}}}
            """, options);
        Check(legacy?.Settings is DriverRuleSettings { Limit: 8 } legacySettings &&
              legacySettings.GetJsDriver(DriverRuleSettings.LimitProperty) is { Enabled: false },
            "Rule settings without a discriminator stopped using the rule ID.");

        using var engine = new Engine();
        var mapper = new ScriptObjectMapper(new([]), new([]), new RulesetService(NullLogger<RulesetService>.Instance, []));
        var opacity = new OpacityFeatureSettings { Opacity = 0.8 };
        opacity.SetJsDriver(OpacityFeatureSettings.OpacityProperty, driver);
        opacity.SetJsDriver(OpacityFeatureSettings.BlendModeProperty, new JsDriverDefinition());
        Check(ConfigureFileHelper.CopyObject<IFeatureSettings>(opacity) is OpacityFeatureSettings featureCopy &&
              featureCopy.GetJsDriver(OpacityFeatureSettings.OpacityProperty) == driver, "Feature interface copy lost the driver.");
        var feature = new FeatureInfo { Settings = opacity };
        mapper.Patch(feature, engine.Evaluate("""
            ({ settings: { opacity: 0.6, $jsDrivers: { Opacity: { enabled: false } } } })
            """), options);
        Check(ReferenceEquals(feature.Settings, opacity) && opacity.Opacity == 0.6 &&
              opacity.GetJsDriver(OpacityFeatureSettings.OpacityProperty) == (driver with { Enabled = false }) &&
              opacity.GetJsDriver(OpacityFeatureSettings.BlendModeProperty) != null && driver.Enabled,
            "A partial patch replaced the settings, mutated the original definition or dropped a sibling.");
        mapper.Patch(opacity, engine.Evaluate("({ $jsDrivers: { Opacity: null } })"), options);
        Check(opacity.GetJsDriver(OpacityFeatureSettings.OpacityProperty) == null &&
              opacity.GetJsDriver(OpacityFeatureSettings.BlendModeProperty) != null,
            "Removing one driver changed another property.");
        mapper.Patch(opacity, engine.Evaluate("({ $jsDrivers: null })"), options);
        Check(opacity.JsDrivers == null, "Clearing all drivers left a serialized dictionary.");

        var component = new ComponentSettings();
        mapper.Patch(component, engine.Evaluate("""
            ({ Settings: { $type: "missing.driver", data: 42, $jsDrivers: { X: { enabled: false } } } })
            """), options);
        var original = component.Settings!;
        var missing = ConfigureFileHelper.CopyObject<IComponentSettings>(original);
        var encoded = JsonSerializer.SerializeToElement(missing, options);
        Check(component.HasMissingSettings && encoded.GetProperty("$type").GetString() == "missing.driver" &&
              encoded.GetProperty("data").GetInt32() == 42 && !encoded.GetProperty("$jsDrivers").GetProperty("X").GetProperty("enabled").GetBoolean(),
            "Unknown plugin settings lost their original payload.");
        try
        {
            mapper.Patch(component, engine.Evaluate("""
                ({ Settings: { $type: "test.driver.strict", unexpected: 1, $jsDrivers: {} } })
                """), options);
            throw new InvalidOperationException("A strict model accepted an unexpected field.");
        }
        catch (JsonException)
        {
            Check(ReferenceEquals(component.Settings, original),
                "A failed typed patch replaced the previous object.");
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
