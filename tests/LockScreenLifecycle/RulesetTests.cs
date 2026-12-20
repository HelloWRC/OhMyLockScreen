using System.Text.Json;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using OhMyLockScreen.Core.Helpers;
using OhMyLockScreen.Core.Helpers.Serialization;
using OhMyLockScreen.Models.Features.Visibility;
using OhMyLockScreen.Models.Rules;
using OhMyLockScreen.Services;
using OhMyLockScreen.Services.Rules;
using OhMyLockScreen.Services.Scene;
using OhMyLockScreen.Shared.Abstractions.Models.Ruleset;
using OhMyLockScreen.Shared.Abstractions.Services;
using OhMyLockScreen.Shared.Extensions.Registry;
using OhMyLockScreen.Shared.Models.Media;
using OhMyLockScreen.Shared.Models.Ruleset;
using OhMyLockScreen.Shared.Models.Scene;
using OhMyLockScreen.Shared.Services;
using Windows.Storage;
using Windows.UI.Core;

internal static class RulesetTests
{
    private sealed class UnannotatedRuleSettings : ObservableObject, IRuleSettings
    {
        public string Label { get; set; } = "default";
    }

    private sealed class InvalidRuleSettings;

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Throws<TException>(Action action, string message) where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            return;
        }

        throw new InvalidOperationException(message);
    }

    private static string SerializeToJson<T>(T value)
    {
        using var stream = new MemoryStream();
        ConfigureFileHelper.SaveConfig(stream, value);
        stream.Position = 0;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static T DeserializeFromJson<T>(string json)
    {
        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json), writable: false);
        return ConfigureFileHelper.LoadConfigUnWrapped<T>(stream);
    }

    public static void Run(Action<string, Action> run)
    {
        AutoJsonPolymorphicRegistrationHelper.DiscoverAndRegisterForAssembly(typeof(IRuleSettings).Assembly);
        AutoJsonPolymorphicRegistrationHelper.DiscoverAndRegisterForAssembly(typeof(CurrentWeatherRuleSettings).Assembly);
        AutoJsonPolymorphicRegistrationHelper.DiscoverAndRegisterForCurrentAssembly();

        var calls = 0;
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IRulesetService, RulesetService>();
        services.AddRule("true", onHandle: _ => true);
        services.AddRule("throw", onHandle: _ => throw new InvalidOperationException());
        services.AddRule("count", onHandle: _ => { calls++; return true; });
        services.AddRule<MediaFieldRuleSettings>("custom");
        using var provider = services.BuildServiceProvider();
        var evaluator = provider.GetRequiredService<IRulesetService>();
        evaluator.RegisterRuleHandler("custom", value => value is MediaFieldRuleSettings { Field: MediaTextField.Artist });

        run("ClassIsland empty, disabled and reversed groups", () =>
        {
            var set = new Ruleset();
            Check(!evaluator.IsRulesetSatisfied(set) && set.Groups[0].State == 0, "Default empty rule should be unknown");
            set.Mode = RulesetLogicalMode.And;
            Check(evaluator.IsRulesetSatisfied(set), "Empty group must be skipped");
            set.Groups[0].IsEnabled = false;
            Check(evaluator.IsRulesetSatisfied(set), "Disabled group must be skipped");
            set.IsReversed = true;
            Check(!evaluator.IsRulesetSatisfied(set), "Root reversal");
            set.Groups.Clear();
            Check(!evaluator.IsRulesetSatisfied(set), "No groups: false even when reversed");
        });
        run("Short circuit resets unvisited states; handler errors become false before reversal", () =>
        {
            var group = new RuleGroup { Rules = [new() { Id = "throw" }, new() { Id = "count", State = 2 }] };
            var set = new Ruleset { Groups = [group] };
            Check(!evaluator.IsRulesetSatisfied(set) && calls == 0 && group.Rules[1].State == 0, "Short circuit");
            group.Rules[0].IsReversed = true;
            group.IsReversed = true;
            Check(!evaluator.IsRulesetSatisfied(set) && calls == 1 && group.Rules.All(r => r.State == 2), "Inversions");
        });
        run("Missing plugin rule settings preserve their discriminator and payload", () =>
        {
            var rule = DeserializeFromJson<Rule>("""{"Id":"test.unknown","Settings":{"$type":"test.extra","Value":[1,2]}}""");
            var copy = ConfigureFileHelper.CopyObject(rule);
            var json = SerializeToJson(copy);
            Check(copy.HasMissingSettings && json.Contains("test.extra") && json.Contains("[1,2]"),
                "Unrecognized rule settings were discarded");
        });
        run("Plugin settings and missing IDs survive round trip, runtime updates do not dirty scene", () =>
        {
            var settings = new MediaFieldRuleSettings { Field = MediaTextField.Artist };
            var rule = new Rule { Id = "custom", Settings = settings };
            var set = new Ruleset { Groups = [new() { Rules = [rule] }] };
            var dirty = 0;
            using var graph = new ObservableSettingsGraph(set, (_, _, _) => dirty++);
            Check(evaluator.IsRulesetSatisfied(set) && dirty == 0, "Runtime state dirtied graph");
            settings.Text = "artist";
            Check(dirty == 1, "Nested plugin settings not observed");
            var json = SerializeToJson(set);
            Check(!json.Contains("\"State\"") && json.Contains("\"$type\":\"omls.media.field\""),
                "Polymorphic $type missing or runtime state persisted");
            var copy = DeserializeFromJson<Ruleset>(json);
            Check(copy.Groups[0].Rules[0].Settings is MediaFieldRuleSettings { Field: MediaTextField.Artist, Text: "artist" },
                "Rule settings did not deserialize directly as typed IRuleSettings");
            Check(evaluator.IsRulesetSatisfied(copy), "Deserialized rule settings not evaluated by handler");
            copy.Groups[0].Rules[0].Id = "missing";
            var before = SerializeToJson(copy);
            Check(!evaluator.IsRulesetSatisfied(copy)
                && copy.Groups[0].Rules[0].Settings is MediaFieldRuleSettings
                && before == SerializeToJson(copy), "Missing plugin data changed");
        });
        run("All built-in and unannotated IRuleSettings round trip with $type and CopyObject isolates instances", () =>
        {
            var weather = new CurrentWeatherRuleSettings { WeatherId = 21, IsFuzzyMatch = true };
            var rain = new RainTimeRuleSettings { RainTimeMinutes = 15, IsRemainingTime = true };
            var media = new MediaFieldRuleSettings { Field = MediaTextField.Title, Text = "^Track", UseRegex = true };
            var custom = new UnannotatedRuleSettings { Label = "plugin" };
            var group = new RuleGroup
            {
                Rules =
                [
                    new() { Id = BuiltinRules.WeatherId, Settings = weather },
                    new() { Id = BuiltinRules.RainId, Settings = rain },
                    new() { Id = BuiltinRules.FieldId, Settings = media },
                    new() { Id = BuiltinRules.PlayingId, Settings = null },
                    new() { Id = "custom.unannotated", Settings = custom }
                ]
            };

            var json = SerializeToJson(group);
            var root = JsonNode.Parse(json)!.AsObject();
            var rulesJson = root["Rules"]!.AsArray();
            Check(rulesJson[0]!["Settings"]!["$type"]!.GetValue<string>() == BuiltinRules.WeatherId, "Weather discriminator mismatch");
            Check(rulesJson[1]!["Settings"]!["$type"]!.GetValue<string>() == BuiltinRules.RainId, "Rain discriminator mismatch");
            Check(rulesJson[2]!["Settings"]!["$type"]!.GetValue<string>() == BuiltinRules.FieldId, "Media field discriminator mismatch");
            Check(rulesJson[3]!["Settings"] == null, "Null rule settings did not stay null");
            var expectedDefaultType = $"{typeof(UnannotatedRuleSettings).FullName};assembly={typeof(UnannotatedRuleSettings).Assembly.GetName().Name}";
            Check(rulesJson[4]!["Settings"]!["$type"]!.GetValue<string>() == expectedDefaultType, "Default discriminator mismatch");

            var restored = DeserializeFromJson<RuleGroup>(json);
            Check(restored.Rules[0].GetSettings<CurrentWeatherRuleSettings>() is { WeatherId: 21, IsFuzzyMatch: true }, "Weather settings lost");
            Check(restored.Rules[1].GetSettings<RainTimeRuleSettings>() is { RainTimeMinutes: 15, IsRemainingTime: true }, "Rain settings lost");
            Check(restored.Rules[2].GetSettings<MediaFieldRuleSettings>() is { Field: MediaTextField.Title, Text: "^Track", UseRegex: true }, "Media field settings lost");
            Check(restored.Rules[3].Settings == null, "Null rule settings materialized unexpectedly");
            Check(restored.Rules[4].GetSettings<UnannotatedRuleSettings>() is { Label: "plugin" }, "Unannotated IRuleSettings lost");

            var copied = ConfigureFileHelper.CopyObject(group);
            Check(copied.Rules[0].Settings is CurrentWeatherRuleSettings
                && !ReferenceEquals(copied.Rules[0].Settings, weather)
                && copied.Rules[2].Settings is MediaFieldRuleSettings
                && !ReferenceEquals(copied.Rules[2].Settings, media)
                && copied.Rules[4].Settings is UnannotatedRuleSettings
                && !ReferenceEquals(copied.Rules[4].Settings, custom),
                "CopyObject did not create independent typed IRuleSettings clones");
        });
        run("Legacy rule JSON without $type remains compatible across direct Ruleset and SceneService loads", () =>
        {
            const string legacyRulesetJson = """
                {
                  "Mode": 0,
                  "IsReversed": false,
                  "Groups": [
                    {
                      "Mode": 1,
                      "IsReversed": false,
                      "IsEnabled": true,
                      "Rules": [
                        {
                          "Settings": { "WeatherId": 21, "IsFuzzyMatch": true },
                          "Id": "classisland.weather.currentWeather",
                          "IsReversed": false
                        },
                        {
                          "IsReversed": true,
                          "Id": "classisland.weather.rainTime",
                          "Settings": { "RainTimeMinutes": 12, "IsRemainingTime": true }
                        },
                        {
                          "IsReversed": false,
                          "Id": "omls.media.field",
                          "Settings": { "Field": 1, "Text": "^Artist$", "UseRegex": true }
                        },
                        {
                          "IsReversed": false,
                          "Id": "omls.media.isPlaying",
                          "Settings": null
                        },
                        {
                          "IsReversed": false,
                          "Id": "legacy.removed.rule",
                          "Settings": { "LegacyFlag": true }
                        }
                      ]
                    }
                  ]
                }
                """;

            var restored = DeserializeFromJson<Ruleset>(legacyRulesetJson);
            Check(restored.Groups[0].Rules[0].Settings is CurrentWeatherRuleSettings { WeatherId: 21, IsFuzzyMatch: true },
                "Legacy weather rule failed even when Settings preceded Id");
            Check(restored.Groups[0].Rules[1].Settings is RainTimeRuleSettings { RainTimeMinutes: 12, IsRemainingTime: true }
                && restored.Groups[0].Rules[1].IsReversed,
                "Legacy rain rule failed to deserialize");
            Check(restored.Groups[0].Rules[2].Settings is MediaFieldRuleSettings { Field: MediaTextField.Artist, Text: "^Artist$", UseRegex: true },
                "Legacy media field rule failed to deserialize");
            Check(restored.Groups[0].Rules[3].Settings == null, "Legacy null rule settings failed");
            Check(restored.Groups[0].Rules[4].Settings == null, "Unknown legacy rule without $type should fall back to null settings");

            var upgradedJson = SerializeToJson(restored);
            var upgradedRules = JsonNode.Parse(upgradedJson)!["Groups"]![0]!["Rules"]!.AsArray();
            Check(upgradedRules[0]!["Settings"]!["$type"]!.GetValue<string>() == BuiltinRules.WeatherId
                && upgradedRules[1]!["Settings"]!["$type"]!.GetValue<string>() == BuiltinRules.RainId
                && upgradedRules[2]!["Settings"]!["$type"]!.GetValue<string>() == BuiltinRules.FieldId,
                "Re-serializing legacy ruleset did not upgrade entries with $type");

            var local = ApplicationData.Current.LocalFolder.Path;
            var sceneId = new Guid("11111111-2222-3333-4444-555555555555");
            var sceneDir = Path.Combine(local, "Scenes", sceneId.ToString("N"));
            Directory.CreateDirectory(sceneDir);
            var legacySceneJson = $$"""
                {
                  "SceneId": "{{sceneId}}",
                  "Name": "LegacyRuleScene",
                  "Layers": [
                    {
                      "Name": "Layer",
                      "Children": [
                        {
                          "Id": "omls.components.text",
                          "Features": [
                            {
                              "Id": "omls.features.visibility.hideByRules",
                              "Settings": {
                                "$type": "omls.features.visibility.hideByRules",
                                "Ruleset": {
                                  "Mode": 0,
                                  "IsReversed": false,
                                  "Groups": [
                                    {
                                      "Mode": 1,
                                      "IsReversed": false,
                                      "IsEnabled": true,
                                      "Rules": [
                                        {
                                          "IsReversed": false,
                                          "Id": "classisland.weather.currentWeather",
                                          "Settings": { "WeatherId": 21, "IsFuzzyMatch": true }
                                        }
                                      ]
                                    }
                                  ]
                                }
                              }
                            }
                          ]
                        }
                      ]
                    }
                  ]
                }
                """;
            File.WriteAllText(Path.Combine(sceneDir, "scene.json"), legacySceneJson);

            using var settingsService = new SettingsService(NullLogger<SettingsService>.Instance, Path.Combine(local, "Settings.json"));
            using var scenes = new SceneService(settingsService, NullLogger<SceneService>.Instance, local);
            scenes.Initialize();
            var loadedScene = scenes.Load(sceneId);
            var hideByRules = loadedScene.Layers[0].Children[0].Features[0].GetSettings<HideByRulesSettings>();
            Check(hideByRules.Ruleset.Groups[0].Rules[0].Settings is CurrentWeatherRuleSettings { WeatherId: 21, IsFuzzyMatch: true },
                "SceneService did not load legacy HideByRules rule settings as typed model");

            var sceneRulesCollection = new ServiceCollection();
            sceneRulesCollection.AddLogging();
            sceneRulesCollection.AddSingleton<IRulesetService, RulesetService>();
            sceneRulesCollection.AddRule<CurrentWeatherRuleSettings>(BuiltinRules.WeatherId,
                onHandle: s => s is CurrentWeatherRuleSettings weather && BuiltinRules.MatchesWeather(weather, "22"));
            using var sceneProvider = sceneRulesCollection.BuildServiceProvider();
            var sceneEvaluator = sceneProvider.GetRequiredService<IRulesetService>();
            Check(sceneEvaluator.IsRulesetSatisfied(hideByRules.Ruleset),
                "Loaded legacy scene ruleset did not evaluate to expected result");
        });
        run("Rule data with a missing type is preserved, malformed settings and missing resolvers are rejected", () =>
        {
            const string unknownDiscriminatorJson = """{"IsReversed":false,"Id":"classisland.weather.currentWeather","Settings":{"$type":"omls.unknown.rule","WeatherId":21}}""";
            var unresolved = DeserializeFromJson<Rule>(unknownDiscriminatorJson);
            Check(unresolved.HasMissingSettings && SerializeToJson(unresolved).Contains("omls.unknown.rule"),
                "A known rule ID overwrote an unavailable plugin settings type");
            const string malformed = """{"Id":"omls.media.field","Settings":{"$type":"omls.media.field","Field":{}}}""";
            Throws<JsonException>(() => DeserializeFromJson<Rule>(malformed), "Invalid known settings must still fail");

            const string scalarSettingsJson = """{"IsReversed":false,"Id":"classisland.weather.currentWeather","Settings":123}""";
            Throws<JsonException>(() => DeserializeFromJson<Rule>(scalarSettingsJson), "Non-object rule settings must throw JsonException");

            const string arraySettingsJson = """{"IsReversed":false,"Id":"classisland.weather.currentWeather","Settings":[]}""";
            Throws<JsonException>(() => DeserializeFromJson<Rule>(arraySettingsJson), "Array rule settings must throw JsonException");

            const string validNewJson = """{"IsReversed":false,"Id":"omls.media.field","Settings":{"$type":"omls.media.field","Field":1}}""";
            const string validLegacyJson = """{"IsReversed":false,"Id":"omls.media.field","Settings":{"Field":1}}""";
            Throws<NotSupportedException>(() => JsonSerializer.Deserialize<Rule>(validNewJson),
                "Default options without AutoJsonPolymorphic resolver must throw NotSupportedException for new JSON");
            Throws<NotSupportedException>(() => JsonSerializer.Deserialize<Rule>(validLegacyJson),
                "Default options without AutoJsonPolymorphic resolver must throw NotSupportedException for legacy JSON");

            Throws<ArgumentException>(() => _ = new RuleRegistryInfo("bad", "Bad", "", typeof(InvalidRuleSettings), null),
                "RuleRegistryInfo accepted a settings type that does not implement IRuleSettings");
        });
        run("Evaluation with null Settings on typed rule uses temporary default without mutating Rule.Settings or dirtying graph", () =>
        {
            var localServices = new ServiceCollection();
            localServices.AddLogging();
            localServices.AddSingleton<IRulesetService, RulesetService>();
            localServices.AddRule<MediaFieldRuleSettings>("default-check",
                onHandle: value => value is MediaFieldRuleSettings { Field: MediaTextField.Title });
            using var localProvider = localServices.BuildServiceProvider();
            var localEvaluator = localProvider.GetRequiredService<IRulesetService>();

            var rule = new Rule { Id = "default-check", Settings = null };
            var set = new Ruleset { Groups = [new() { Rules = [rule] }] };
            var dirty = 0;
            using var graph = new ObservableSettingsGraph(set, (_, _, _) => dirty++);
            Check(localEvaluator.IsRulesetSatisfied(set), "Default temporary settings should satisfy handler");
            Check(rule.Settings == null, "Evaluation mutated Rule.Settings");
            Check(dirty == 0, "Evaluation triggered ObservableSettingsGraph dirty callback");
        });
        run("Weather code sets and signed rain thresholds match ClassIsland", () =>
        {
            var weather = new CurrentWeatherRuleSettings { WeatherId = 21 };
            Check(!BuiltinRules.MatchesWeather(weather, "22") && BuiltinRules.MatchesWeather(weather, "21"), "Exact weather");
            weather.IsFuzzyMatch = true;
            Check(BuiltinRules.MatchesWeather(weather, "22") && !BuiltinRules.MatchesWeather(weather, "0"), "Combination codes");
            foreach (var ending in new[] { false, true })
            {
                var threshold = new RainTimeRuleSettings { RainTimeMinutes = 5, IsRemainingTime = ending };
                var sign = ending ? -1 : 1;
                Check(BuiltinRules.MatchesRain(threshold, 5 * sign) && !BuiltinRules.MatchesRain(threshold, -sign) &&
                    !BuiltinRules.MatchesRain(threshold, 0) && !BuiltinRules.MatchesRain(threshold, 6 * sign), "Rain boundary");
            }
        });
        run("All media fields use the media text format; regex, session and clock boundaries", () =>
        {
            var now = DateTimeOffset.UtcNow;
            var state = new MediaState { HasSession = true, IsPlaying = true, Title = "Track", Artist = "Artist", Position = TimeSpan.FromSeconds(4),
                LastUpdatedTime = now, EndTime = TimeSpan.FromMinutes(2), TrackNumber = 5 };
            foreach (var field in Enum.GetValues<MediaTextField>())
            {
                var settings = new MediaFieldRuleSettings { Field = field, Text = state.GetText(field, now) };
                Check(settings.Matches(state, now) && !settings.Matches(MediaState.Empty, now), field.ToString());
            }
            var match = new MediaFieldRuleSettings { Field = MediaTextField.Position, Text = "0:05" };
            Check(!match.Matches(state, now) && match.Matches(state, now.AddSeconds(1)), "Clock update");
            match.Field = MediaTextField.Title;
            match.Text = "track";
            Check(!match.Matches(state, now), "Exact match must be case sensitive");
            match.UseRegex = true;
            match.Text = "^Tr";
            Check(match.Matches(state, now), "Regex match");
            match.Text = "[";
            Check(!match.Matches(state, now), "Invalid regex");
        });
        run("Unloaded observations discard queued evaluations", () =>
        {
            var dispatcher = new CoreDispatcher();
            var updates = 0;
            using var observation = new RulesetObservation(evaluator, new Ruleset(), dispatcher, _ => updates++);
            evaluator.NotifyStatusChanged();
            evaluator.NotifyStatusChanged();
            Check(updates == 1 && dispatcher.PendingCallbacks == 1, "Status notifications not marshalled and coalesced");
            observation.Dispose();
            dispatcher.Drain();
            Check(updates == 1, "Stale callback after disposal");
        });
    }
}
