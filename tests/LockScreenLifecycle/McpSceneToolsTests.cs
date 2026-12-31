using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OhMyLockScreen;
using OhMyLockScreen.Abstractions.Services.Http;
using OhMyLockScreen.Abstractions.Services.Mcp;
using OhMyLockScreen.Controls.Components;
using OhMyLockScreen.Controls.Editor;
using OhMyLockScreen.Core;
using OhMyLockScreen.Core.Helpers.Serialization;
using OhMyLockScreen.Hosting;
using OhMyLockScreen.Models.Features.Appearance;
using OhMyLockScreen.Models.Features.Layout;
using OhMyLockScreen.Models.Http;
using OhMyLockScreen.Models.Mcp;
using OhMyLockScreen.Models.Rules;
using OhMyLockScreen.Models.Scene;
using OhMyLockScreen.Services;
using OhMyLockScreen.Services.Features.Appearance;
using OhMyLockScreen.Services.Features.Layout;
using OhMyLockScreen.Services.Features.Visibility;
using OhMyLockScreen.Services.Http;
using OhMyLockScreen.Services.Mcp;
using OhMyLockScreen.Services.Mcp.Tools;
using OhMyLockScreen.Services.Rules;
using OhMyLockScreen.Services.Scene;
using OhMyLockScreen.Services.Scripting;
using OhMyLockScreen.Shared.Abstractions.Controls.Scene;
using OhMyLockScreen.Shared.Abstractions.Models.FeatureHost;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Abstractions.Services;
using OhMyLockScreen.Shared.Abstractions.Services.Mcp;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using OhMyLockScreen.Shared.Abstractions.Services.Scripting;
using OhMyLockScreen.Shared.Attributes.Schema;
using OhMyLockScreen.Shared.Extensions.FeatureHost;
using OhMyLockScreen.Shared.Extensions.Mcp;
using OhMyLockScreen.Shared.Extensions.Registry;
using OhMyLockScreen.Shared.Extensions.Scene;
using OhMyLockScreen.Shared.Extensions.Scripting;
using OhMyLockScreen.Shared.Models.Scene;
using OhMyLockScreen.Shared.Models.Scripting;
using OhMyLockScreen.Shared.Services.FeatureHost;
using OhMyLockScreen.Shared.Services.Scene;
using OhMyLockScreen.ViewModels;
using OhMyLockScreen.Views;
using Windows.Storage;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

internal static class McpSceneToolsTests
{
    private static string SettingsPath => Path.Combine(ApplicationData.Current.LocalFolder.Path, "Settings.json");

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new Exception(message);
        }
    }

    internal static async Task RunAsync(Action<string, Action> run, Func<string, Func<Task>, Task> runAsync)
    {
        await runAsync("Local MCP, Microsoft.Extensions.AI and HTTP share scoped plugin tools and desktop lifetime", async () =>
        {
            using var queue = new McpServerTests.RealHttpSysTestQueueController();
            var port = await queue.ReserveFreePortAsync();
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var host = BuildFullMcpHost(queue, new LocalHttpOptions { Port = port }, services =>
            {
                services.AddSingleton(started);
                services.AddScoped<InvocationScope>();
                services.AddMcpTools<PluginTools>();
            });
            IAppHost.Host = host;
            var settings = host.Services.GetRequiredService<SettingsService>();
            await settings.LoadSettingsAsync();
            settings.Settings.EnableMcpServer = false;
            await host.StartAsync();

            var server = host.Services.GetRequiredService<LocalHttpServer>();
            var local = host.Services.GetRequiredService<IMcpToolService>();
            var agent = host.Services.GetRequiredService<IAgentToolProvider>();
            Check(local.GetTools().Count == 0 && agent.GetTools().Count == 0, "Lock screen exposed tools.");
            server.NotifyDesktopActivated();
            await server.WaitForPendingWorkAsync();
            var rootLease = queue.LastLease;
            var tools = local.GetTools();
            var plugin = tools.Single(tool => tool.Name == "plugin_echo");
            Check(tools.Count == 13 && plugin.Annotations?.ReadOnlyHint == true &&
                  plugin.InputSchema.GetProperty("properties").TryGetProperty("value", out _), "Plugin schema or annotations missing.");
            plugin.Name = "mutated";
            var args = new Dictionary<string, object?> { ["value"] = 42 };
            var echo = await local.CallToolAsync("plugin_echo", args);
            Check(echo.StructuredContent?.GetProperty("value").GetInt32() == 42, "Local structured result lost.");
            var missing = await local.CallToolAsync("plugin_echo");
            Check(missing.IsError == true, "Missing required argument did not produce a tool error.");
            var failure = await local.CallToolAsync("plugin_echo", new Dictionary<string, object?> { ["value"] = -1 });
            Check(failure.IsError == true && !failure.Content.OfType<TextContentBlock>().Single().Text.Contains("private"),
                "Plugin exception details escaped the tool boundary.");
            var version = await local.CallToolAsync("get_app_version");
            Check(version.Content.OfType<TextContentBlock>().Single().Text.Contains(IAppHost.AppVersion),
                "Duplicate registration replaced a built-in tool.");
            var function = agent.GetTools().Single(item => item.Name == "plugin_echo");
            var ai = await function.InvokeAsync(new AIFunctionArguments(args));
            Check(ai is JsonElement data && data.GetProperty("value").GetInt32() == 42 &&
                  data.GetProperty("scope").GetString() != echo.StructuredContent!.Value.GetProperty("scope").GetString(),
                "Agent invocation lost output or reused the previous request scope.");
            Check(queue.OpenCalls == 1 && queue.LastLease == rootLease, "In-process tool calls replaced the root queue.");

            settings.Settings.EnableMcpServer = true;
            await server.WaitForPendingWorkAsync();
            using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false });
            await using (var client = await CreateSdkClientAsync(http, port))
            {
                var external = await client.ListToolsAsync();
                Check(external.Select(item => item.Name).Order().SequenceEqual(agent.GetTools().Select(item => item.Name).Order()),
                    "HTTP and in-process discovery differ.");
                var remote = external.Single(item => item.Name == function.Name);
                Check(JsonElement.DeepEquals(remote.JsonSchema, function.JsonSchema) &&
                      JsonElement.DeepEquals(remote.ReturnJsonSchema!.Value, function.ReturnJsonSchema!.Value),
                    "Input or output schemas differ.");
                var response = await client.CallToolAsync(function.Name, args);
                Check(response.StructuredContent?.GetProperty("value").GetInt32() == 42, "HTTP plugin invocation failed.");
            }
            settings.Settings.EnableMcpServer = false;
            await server.WaitForPendingWorkAsync();
            var error = await local.CallToolAsync("list_features", new Dictionary<string, object?> { ["target"] = "bad" });
            Check(error.IsError == true && server.State == LocalHttpServerState.Running, "Local tool or root route stopped when MCP was disabled.");

            var waiting = local.CallToolAsync("plugin_wait");
            await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
            server.NotifyDesktopDeactivated();
            try
            {
                await waiting.WaitAsync(TimeSpan.FromSeconds(3));
                throw new Exception("Desktop deactivation did not cancel the plugin call.");
            }
            catch (OperationCanceledException) { }
            try
            {
                await function.InvokeAsync(new AIFunctionArguments(args));
                throw new Exception("A cached function still ran after desktop deactivation.");
            }
            catch (InvalidOperationException) { }
            server.NotifyDesktopActivated();
            Check((await local.CallToolAsync("plugin_echo", args)).IsError != true, "Desktop reactivation failed.");
        });

        await runAsync("MCP advertises all 11 tools and lists components, features, and rules accurately", async () =>
        {
            using var queueController = new McpServerTests.RealHttpSysTestQueueController();
            var port = await queueController.ReserveFreePortAsync();
            using var host = BuildFullMcpHost(queueController, new LocalHttpOptions { Port = port });
            await StartMcpHostAsync(host);

            using var handler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false };
            using var httpClient = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
            await using var client = await CreateSdkClientAsync(httpClient, port);

            var tools = await client.ListToolsAsync();
            string[] expectedTools =
            [
                "get_app_version",
                "list_components",
                "list_features",
                "list_rules",
                "get_schema_component",
                "get_schema_feature",
                "get_schema_rule",
                "get_schema_scene",
                "run_script",
                "upload_blob",
                "get_screenshot"
            ];
            Check(tools.Count == expectedTools.Length, $"Expected {expectedTools.Length} tools, got {tools.Count}.");
            foreach (var name in expectedTools)
            {
                Check(tools.Any(t => t.Name == name), $"Missing advertised MCP tool '{name}'.");
            }

            var compResult = await CallJsonToolAsync(client, "list_components");
            var components = compResult["components"]!.AsArray();
            Check(components.Count == 13, $"Expected 13 components, got {components.Count}.");
            var containerItem = components.First(c => c?["id"]?.GetValue<string>() == ContainerComponent.Id)!;
            Check(containerItem["isContainer"]?.GetValue<bool>() == true, "Container component must report isContainer=true.");
            Check(containerItem["settingsTypeDiscriminator"]?.GetValue<string>() == "omls.container", "Container discriminator mismatch.");

            var allFeatures = await CallJsonToolAsync(client, "list_features");
            Check(allFeatures["features"]!.AsArray().Count == 14, $"Expected 14 features, got {allFeatures["features"]!.AsArray().Count}.");

            var sceneFeatures = await CallJsonToolAsync(client, "list_features", new Dictionary<string, object?> { ["target"] = "scene" });
            var sceneFeatureIds = sceneFeatures["features"]!.AsArray().Select(f => f!["id"]!.GetValue<string>()).ToHashSet();
            Check(sceneFeatureIds.Contains("omls.features.appearance.shadow"), "ShadowFeature should apply to scene.");
            Check(!sceneFeatureIds.Contains("omls.features.appearance.border"), "BorderFeature must not apply to scene.");
            Check(!sceneFeatureIds.Contains("omls.features.layout.parallax"), "ParallaxFeature must not apply to scene.");

            var layerFeatures = await CallJsonToolAsync(client, "list_features", new Dictionary<string, object?> { ["target"] = "layer" });
            var layerFeatureIds = layerFeatures["features"]!.AsArray().Select(f => f!["id"]!.GetValue<string>()).ToHashSet();
            Check(layerFeatureIds.Contains("omls.features.layout.parallax"), "ParallaxFeature should apply to layer.");

            var badTarget = await client.CallToolAsync("list_features", new Dictionary<string, object?> { ["target"] = "invalid" });
            Check(badTarget.IsError == true, "Invalid target in list_features must return IsError=true.");

            var rulesResult = await CallJsonToolAsync(client, "list_rules");
            var rules = rulesResult["rules"]!.AsArray();
            Check(rules.Count == 5, $"Expected 5 rules, got {rules.Count}.");
            var sessionRule = rules.First(r => r?["id"]?.GetValue<string>() == BuiltinRules.HasSessionId)!;
            Check(sessionRule["hasSettings"]?.GetValue<bool>() == false, "omls.media.hasSession should have hasSettings=false.");
            var playingRule = rules.First(r => r?["id"]?.GetValue<string>() == BuiltinRules.PlayingId)!;
            Check(playingRule["hasSettings"]?.GetValue<bool>() == false, "omls.media.isPlaying should have hasSettings=false.");
        });

        await runAsync("Schema tools export all models off-UI-thread with SchemaAnnotation constraints and Brush/enum metadata", async () =>
        {
            using var queueController = new McpServerTests.RealHttpSysTestQueueController();
            var port = await queueController.ReserveFreePortAsync();
            using var host = BuildFullMcpHost(queueController, new LocalHttpOptions { Port = port });
            await StartMcpHostAsync(host);

            using var handler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false };
            using var httpClient = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
            await using var client = await CreateSdkClientAsync(httpClient, port);

            // Run schema export explicitly on a thread-pool thread to ensure UI-affine settings constructors are never invoked.
            await Task.Run(async () =>
            {
                var compRegistry = host.Services.GetRequiredService<ComponentRegistryService>();
                foreach (var comp in compRegistry.Registered)
                {
                    var res = await CallJsonToolAsync(client, "get_schema_component", new Dictionary<string, object?> { ["id"] = comp.Id });
                    Check(res["hasSettings"]?.GetValue<bool>() == true, $"Component {comp.Id} schema should have settings.");
                    Check(res["schema"] is JsonObject, $"Component {comp.Id} schema must be an object.");
                }

                var featRegistry = host.Services.GetRequiredService<FeatureRegistryService>();
                foreach (var feat in featRegistry.Registered)
                {
                    var res = await CallJsonToolAsync(client, "get_schema_feature", new Dictionary<string, object?> { ["id"] = feat.Id });
                    Check(res["hasSettings"]?.GetValue<bool>() == true, $"Feature {feat.Id} schema should have settings.");
                    Check(res["schema"] is JsonObject, $"Feature {feat.Id} schema must be an object.");
                }

                var ruleRegistry = host.Services.GetRequiredService<IRulesetService>();
                foreach (var rule in ruleRegistry.Rules.Values)
                {
                    var res = await CallJsonToolAsync(client, "get_schema_rule", new Dictionary<string, object?> { ["id"] = rule.Id });
                    Check(res["hasSettings"]?.GetValue<bool>() == (rule.SettingsType != null), $"Rule {rule.Id} hasSettings mismatch.");
                }
            });

            // Verify SchemaAnnotation metadata on ShadowFeatureSettings & AudioSpectrumComponentSettings & BackgroundSettings
            var shadowSchema = await CallJsonToolAsync(client, "get_schema_feature", new Dictionary<string, object?> { ["id"] = "omls.features.appearance.shadow" });
            var blurProp = shadowSchema["schema"]!["properties"]!["BlurRadius"]!;
            Check(blurProp["minimum"]?.GetValue<double>() == 0 && blurProp["maximum"]?.GetValue<double>() == 100, "Shadow BlurRadius min/max missing.");
            Check(blurProp["x-unit"]?.GetValue<string>() == "DIP", "Shadow BlurRadius x-unit missing.");
            Check(!string.IsNullOrWhiteSpace(blurProp["description"]?.GetValue<string>()), "Shadow BlurRadius description missing.");

            var spectrumSchema = await CallJsonToolAsync(client, "get_schema_component", new Dictionary<string, object?> { ["id"] = "omls.components.audioSpectrum" });
            var colorSourceProp = spectrumSchema["schema"]!["properties"]!["ColorSource"]!;
            Check(colorSourceProp["x-enumValues"]?["MediaCover"]?.GetValue<int>() == 0, "Enum x-enumValues missing.");
            Check(!string.IsNullOrWhiteSpace(colorSourceProp["x-enumDescriptions"]?["MediaCover"]?.GetValue<string>()), "Enum x-enumDescriptions missing.");

            var brushSchema = await CallJsonToolAsync(client, "get_schema_scene", new Dictionary<string, object?> { ["target"] = "brush" });
            var brushVariants = brushSchema["schema"]!["oneOf"]!.AsArray();
            Check(brushVariants.Count == 5, $"Expected 5 brush variants, got {brushVariants.Count}.");

            var containerSchema = await CallJsonToolAsync(client, "get_schema_component", new Dictionary<string, object?> { ["id"] = ContainerComponent.Id });
            Check(containerSchema.ToJsonString().Length < 20_000, "Container schema unexpectedly expanded all nested polymorphic types.");

            var sceneSchema = await CallJsonToolAsync(client, "get_schema_scene", new Dictionary<string, object?> { ["target"] = "scene" });
            Check(sceneSchema["schema"]!["properties"]!["Background"]!["properties"]!["ParallaxStrength"]!["maximum"]?.GetValue<double>() == 200, "Scene Background ParallaxStrength annotation missing.");

            // Custom plugin-annotated type schema export
            var exporter = host.Services.GetRequiredService<McpSchemaExporter>();
            var customSchema = exporter.ExportTypeSchema(typeof(PluginAnnotatedSample));
            var thresholdNode = customSchema["properties"]!["Threshold"]!;
            Check(thresholdNode["description"]?.GetValue<string>() == "插件自定义阈值说明", "Custom SchemaAnnotation description missing.");
            Check(thresholdNode["minimum"]?.GetValue<double>() == 1 && thresholdNode["maximum"]?.GetValue<double>() == 99, "Custom SchemaAnnotation bounds missing.");
            Check(thresholdNode["x-unit"]?.GetValue<string>() == "ms", "Custom SchemaAnnotation unit missing.");

            var unknownComp = await client.CallToolAsync("get_schema_component", new Dictionary<string, object?> { ["id"] = "omls.components.doesNotExist" });
            Check(unknownComp.IsError == true, "Unknown component schema query must return IsError=true.");
        });

        await runAsync("run_script edits live editor tree, syncs ViewModel, enforces feature targets, and persists changes", async () =>
        {
            using var queueController = new McpServerTests.RealHttpSysTestQueueController();
            var port = await queueController.ReserveFreePortAsync();
            using var host = BuildFullMcpHost(queueController, new LocalHttpOptions { Port = port });
            await StartMcpHostAsync(host);

            var scenes = host.Services.GetRequiredService<ISceneService>();
            var session = host.Services.GetRequiredService<SceneEditorSessionService>();
            var window = Window.Current;
            var frame = new Frame();
            using var windowReg = session.RegisterDesktopWindow(window, frame);

            var editorVm = host.Services.GetRequiredService<SceneEditorViewModel>();
            editorVm.Open(scenes.ActiveSceneId);
            using var editorReg = session.RegisterEditor(new FakeEditorSessionHandle(editorVm, window.Dispatcher));

            using var handler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false };
            using var httpClient = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
            await using var client = await CreateSdkClientAsync(httpClient, port);

            // Cross-thread dispatch test: background call awaits UI dispatcher -> drain loop executes it.
            var editScript = """
                console.log("editing scene:", omls.scene.name);
                const layer = omls.addLayer({ name: "McpLayer", kind: "Canvas" });
                const textComp = omls.addComponent(layer, "omls.components.text", {
                    name: "Greeting",
                    settings: { text: "Hello MCP" },
                    features: {
                        "omls.features.appearance.text": { fontSize: 42 },
                        "omls.features.appearance.foreground": { foreground: "#FF336699" },
                        "omls.features.appearance.shadow": { blurRadius: 18, offsetY: 6 }
                    }
                });
                omls.patch(omls.getFeature(textComp, "omls.features.layout.layout").settings, {
                    isAutoWidth: false,
                    width: 300,
                    margin: { left: 40, top: 80, right: 0, bottom: 0 }
                });
                const copy = omls.duplicateNode(textComp);
                copy.name = "Greeting Copy";
                const fromJsonFont = omls.fromJson({
                    "$type": "omls.features.appearance.font",
                    "fontFamilyName": "Segoe UI",
                    "fontWeight": 700
                });
                omls.setFeature(copy, "omls.features.appearance.font", { fontWeight: fromJsonFont.fontWeight, fontFamilyName: fromJsonFont.fontFamilyName });
                const found = omls.findNodeById(copy.nodeId);
                const parent = omls.getParent(copy);
                const selectedOk = omls.select(copy);
                omls.sceneService.save();
                return {
                    layerId: layer.nodeId,
                    textId: textComp.nodeId,
                    copyId: copy.nodeId,
                    foundSame: found != null && found.nodeId === copy.nodeId,
                    parentIsLayer: parent != null && parent.nodeId === layer.nodeId,
                    selectedOk,
                    resolution: omls.getCanvasResolution(),
                    resolutionJsWidth: omls.getCanvasResolution().width,
                    tree: omls.getTree(),
                    fontsCount: omls.getFontFamilies().length,
                    brush: omls.createBrush("#FF112233")
                };
                """;

            var scriptPayload = await RunWithDispatcherDrainAsync(window, () =>
                CallJsonToolAsync(client, "run_script", new Dictionary<string, object?> { ["script"] = editScript }));

            Check(scriptPayload["success"]?.GetValue<bool>() == true, $"Edit script failed: {scriptPayload}");
            Check(scriptPayload["logs"]!.AsArray().Count == 1, "Expected 1 console log entry.");
            var resObj = scriptPayload["result"]!.AsObject();
            Check(resObj["foundSame"]?.GetValue<bool>() == true, "findNodeById did not find created copy.");
            Check(resObj["parentIsLayer"]?.GetValue<bool>() == true, "getParent did not return layer.");
            Check(resObj["selectedOk"]?.GetValue<bool>() == true, "omls.select did not update selection.");
            Check(resObj["resolution"]?["Width"]?.GetValue<int>() == 1920 && resObj["resolutionJsWidth"]?.GetValue<int>() == 1920, "getCanvasResolution width mismatch.");
            Check(resObj["brush"]?["$type"]?.GetValue<string>() == "solid" && resObj["brush"]?["Color"]?.GetValue<string>() == "#FF112233", "createBrush serialization mismatch.");

            // Verify live ViewModel and persistence round-trip
            var copyGuid = Guid.Parse(resObj["copyId"]!.GetValue<string>());
            Check(editorVm.SelectedModel is ComponentSettings sel && sel.NodeId == copyGuid, "EditorViewModel selection did not sync.");
            Check(editorVm.Roots[0].Children.Any(c => c.Model is LayerSettings l && l.Name == "McpLayer"), "EditorViewModel tree did not update.");

            var reloaded = scenes.Load(scenes.ActiveSceneId);
            var reloadedCopy = reloaded.FindNodeById(copyGuid) as ComponentSettings;
            Check(reloadedCopy != null && reloadedCopy.Name == "Greeting Copy", "Saved scene did not persist duplicated node.");
            Check(reloadedCopy!.GetSettings<TextComponentSettings>().Text == "Hello MCP", "Saved scene lost text component settings.");

            var liveText = ((ComponentSettings)editorVm.SelectedModel!).GetSettings<TextComponentSettings>();
            liveText.SetTemporaryValue(TextComponentSettings.TextProperty, "temporary");
            var snapshot = await RunWithDispatcherDrainAsync(window, () =>
                CallJsonToolAsync(client, "run_script", new Dictionary<string, object?>
                {
                    ["script"] = $$"""
                        const model = omls.findNodeById("{{copyGuid}}").settings;
                        omls.patch(model, { text: "edited" });
                        omls.sceneService.save();
                        return { effective: model.text, model, snapshot: JSON.parse(omls.toJson(model)) };
                        """
                }));
            var result = snapshot["result"];
            Check(result?["effective"]?.GetValue<string>() == "temporary" &&
                result["model"]?["Text"]?.GetValue<string>() == "edited" &&
                result["snapshot"]?["Text"]?.GetValue<string>() == "edited",
                $"Script reads and model serialization used the wrong value: {snapshot}");
            var saved = (ComponentSettings)scenes.Load(scenes.ActiveSceneId).FindNodeById(copyGuid)!;
            Check(saved.GetSettings<TextComponentSettings>().Text == "edited", "Script persisted an override.");
            liveText.ClearTemporaryValue(TextComponentSettings.TextProperty);
            Check(liveText.Text == "edited", "Script patch did not reach the underlying setting.");

            var textDriver = new JsDriverDefinition { Script = "return () => 'driven';" };
            liveText.SetJsDriver(TextComponentSettings.TextProperty, textDriver);
            var originalId = Guid.Parse(resObj["textId"]!.GetValue<string>());
            var driverPatch = await RunWithDispatcherDrainAsync(window, () =>
                CallJsonToolAsync(client, "run_script", new Dictionary<string, object?>
                {
                    ["script"] = $$"""
                        const source = omls.findNodeById("{{copyGuid}}");
                        const target = omls.findNodeById("{{originalId}}");
                        omls.patch(target, { settings: JSON.parse(omls.toJson(source)).Settings });
                        omls.patch(source, { settings: { $jsDrivers: { Text: { enabled: false } } } });
                        omls.sceneService.save();
                        return true;
                        """
                }));
            var savedTarget = (ComponentSettings)scenes.Load(scenes.ActiveSceneId).FindNodeById(originalId)!;
            var savedText = savedTarget.GetSettings<TextComponentSettings>();
            Check(driverPatch["success"]?.GetValue<bool>() == true && savedText.Text == "edited" &&
                  savedText.GetJsDriver(TextComponentSettings.TextProperty) == textDriver &&
                  ReferenceEquals(((ComponentSettings)editorVm.SelectedModel!).Settings, liveText) &&
                  liveText.GetJsDriver(TextComponentSettings.TextProperty) == (textDriver with { Enabled = false }),
                $"Typed or partial settings patch lost the text driver: {driverPatch}");

            // Verify expression-style script (without top-level return) works too
            var exprResult = await RunWithDispatcherDrainAsync(window, () =>
                CallJsonToolAsync(client, "run_script", new Dictionary<string, object?>
                {
                    ["script"] = "omls.findNodes({ kind: 'component', nameContains: 'Greeting' }).length"
                }));
            Check(exprResult["success"]?.GetValue<bool>() == true && exprResult["result"]?.GetValue<int>() == 2,
                $"Expression script failed or count mismatch: {exprResult}");

            // Verify feature target compatibility rejection (border only applies to ComponentPresenter, not SceneSettings)
            var badFeatureCall = await CallToolWithDrainAsync(window, () =>
                client.CallToolAsync("run_script", new Dictionary<string, object?>
                {
                    ["script"] = "omls.setFeature(omls.scene, 'omls.features.appearance.border', {}); return true;"
                }));
            Check(badFeatureCall.IsError == true, "Incompatible feature target must return IsError=true.");
        });

        await runAsync("run_script handles no-editor mode, sceneService.open navigation, security sandbox, timeouts, and plugin extensions", async () =>
        {
            using var queueController = new McpServerTests.RealHttpSysTestQueueController();
            var port = await queueController.ReserveFreePortAsync();
            using var host = BuildFullMcpHost(
                queueController,
                new LocalHttpOptions { Port = port },
                services =>
                {
                    services.AddScriptType<PluginAnnotatedSample>("PluginConfig");
                    services.AddScriptGlobal("pluginPing", _ => "pong");
                    services.AddScriptOmlsExtension("pluginExt", _ => new PluginExtensionApi());
                    services.AddScriptContributor<TestScriptContributor>();
                });
            await StartMcpHostAsync(host);

            var scenes = host.Services.GetRequiredService<ISceneService>();
            var session = host.Services.GetRequiredService<SceneEditorSessionService>();
            var window = Window.Current;
            var frame = new Frame();
            frame.Navigate(typeof(SceneManagerPage));
            using var windowReg = session.RegisterDesktopWindow(window, frame);

            IDisposable? openedEditorReg = null;
            SceneEditorPage.OnNavigatedToHook = (_, navArgs) =>
            {
                var vm = host.Services.GetRequiredService<SceneEditorViewModel>();
                var targetId = navArgs.Parameter is Guid g && g != Guid.Empty ? g : scenes.ActiveSceneId;
                vm.Open(targetId);
                openedEditorReg?.Dispose();
                openedEditorReg = session.RegisterEditor(new FakeEditorSessionHandle(vm, window.Dispatcher));
            };

            try
            {
                using var handler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false };
                using var httpClient = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
                await using var client = await CreateSdkClientAsync(httpClient, port);

                // When editor is not open, omls.scene & omls.selected are null, sceneService creates & opens editor!
                var openScript = """
                    const initialNull = omls.scene === null && omls.selected === null;
                    const created = omls.sceneService.create("Agent Created Scene");
                    const openRes = omls.sceneService.open(created.sceneId);
                    const nowOpen = omls.scene !== null && omls.scene.sceneId === created.sceneId;
                    return {
                        initialNull,
                        createdId: created.sceneId,
                        opened: openRes.opened,
                        nowOpen,
                        pluginGlobal: pluginPing,
                        pluginExt: omls.pluginExt.echo("ok"),
                        pluginTypeCreated: new omls.types.PluginConfig().label,
                        contributorValue: omls.contributorExt.tag
                    };
                    """;

                var openPayload = await RunWithDispatcherDrainAsync(window, () =>
                    CallJsonToolAsync(client, "run_script", new Dictionary<string, object?> { ["script"] = openScript }));

                Check(openPayload["success"]?.GetValue<bool>() == true, $"Open script failed: {openPayload}");
                var openRes = openPayload["result"]!;
                Check(openRes["initialNull"]?.GetValue<bool>() == true, "omls.scene/selected must be null before editor opens.");
                Check(openRes["opened"]?.GetValue<bool>() == true && openRes["nowOpen"]?.GetValue<bool>() == true, "sceneService.open did not navigate and attach editor.");
                Check(frame.Content is SceneEditorPage, "Desktop Frame did not navigate to SceneEditorPage.");
                Check(openRes["pluginGlobal"]?.GetValue<string>() == "pong", "Plugin AddScriptGlobal failed.");
                Check(openRes["pluginExt"]?.GetValue<string>() == "echo:ok", "Plugin AddScriptOmlsExtension failed.");
                Check(openRes["pluginTypeCreated"]?.GetValue<string>() == "default-plugin", "Plugin AddScriptType failed.");
                Check(openRes["contributorValue"]?.GetValue<string>() == "contrib-v1", "Plugin IScriptHostContributor failed.");

                // Sandbox: reflection, GetType, System.IO, System.Diagnostics, importNamespace must fail
                string[] blockedScripts =
                [
                    "return typeof System !== 'undefined';",
                    "return omls.scene.GetType();",
                    "return importNamespace('System.IO').File.Exists('C:\\\\Windows\\\\win.ini');",
                    "return System.Diagnostics.Process.GetCurrentProcess();"
                ];
                foreach (var blocked in blockedScripts)
                {
                    var call = await CallToolWithDrainAsync(window, () =>
                        client.CallToolAsync("run_script", new Dictionary<string, object?> { ["script"] = blocked }));
                    if (blocked.Contains("typeof System"))
                    {
                        var node = JsonNode.Parse(call.Content.OfType<TextContentBlock>().Single().Text)!;
                        Check(node["result"]?.GetValue<bool>() == false, "System must be undefined in sandbox.");
                    }
                    else
                    {
                        Check(call.IsError == true, $"Blocked CLR escape should fail: {blocked}");
                    }
                }

                // Timeout & SyntaxError handling
                var timeoutCall = await CallToolWithDrainAsync(window, () =>
                    client.CallToolAsync("run_script", new Dictionary<string, object?>
                    {
                        ["script"] = "while (true) {}",
                        ["timeoutMs"] = 150
                    }));
                Check(timeoutCall.IsError == true, "Infinite loop must be aborted with IsError=true.");

                var syntaxCall = await CallToolWithDrainAsync(window, () =>
                    client.CallToolAsync("run_script", new Dictionary<string, object?> { ["script"] = "const x = ;" }));
                Check(syntaxCall.IsError == true, "Syntax error must return IsError=true.");
            }
            finally
            {
                openedEditorReg?.Dispose();
            }
        });

        await runAsync("upload_blob and get_screenshot support raw/DataURI blobs and custom logical resolutions without touching Blobs/", async () =>
        {
            using var queueController = new McpServerTests.RealHttpSysTestQueueController();
            var port = await queueController.ReserveFreePortAsync();
            using var host = BuildFullMcpHost(queueController, new LocalHttpOptions { Port = port });
            await StartMcpHostAsync(host);

            var scenes = host.Services.GetRequiredService<ISceneService>();
            var session = host.Services.GetRequiredService<SceneEditorSessionService>();
            var window = Window.Current;
            var frame = new Frame();
            using var windowReg = session.RegisterDesktopWindow(window, frame);

            using var handler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false };
            using var httpClient = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
            await using var client = await CreateSdkClientAsync(httpClient, port);

            // Missing sceneId with no open editor must return error
            var noSceneUpload = await client.CallToolAsync("upload_blob", new Dictionary<string, object?>
            {
                ["contentBase64"] = Convert.ToBase64String([1, 2, 3, 4])
            });
            Check(noSceneUpload.IsError == true, "upload_blob without sceneId or open editor must fail.");

            // Screenshot without open editor must return error
            var noEditorShot = await CallToolWithDrainAsync(window, () =>
                client.CallToolAsync("get_screenshot"));
            Check(noEditorShot.IsError == true, "get_screenshot without open editor must fail.");

            // Open editor handle
            var editorVm = host.Services.GetRequiredService<SceneEditorViewModel>();
            editorVm.Open(scenes.ActiveSceneId);
            var fakeHandle = new FakeEditorSessionHandle(editorVm, window.Dispatcher);
            using var editorReg = session.RegisterEditor(fakeHandle);

            // Raw Base64 upload into active open scene
            byte[] payload1 = [0x89, 0x50, 0x4E, 0x47, 10, 20, 30, 40];
            var expectedHash1 = Convert.ToHexStringLower(SHA256.HashData(payload1));
            var upload1 = await CallJsonToolAsync(client, "upload_blob", new Dictionary<string, object?>
            {
                ["contentBase64"] = Convert.ToBase64String(payload1)
            });
            Check(upload1["blobId"]?.GetValue<string>() == expectedHash1, "upload_blob SHA-256 mismatch.");
            Check(upload1["byteLength"]?.GetValue<int>() == payload1.Length, "upload_blob byteLength mismatch.");

            // Data URI upload with explicit sceneId
            var secondScene = scenes.Create("Blob Target");
            byte[] payload2 = Encoding.UTF8.GetBytes("hello-omls-blob-asset");
            var expectedHash2 = Convert.ToHexStringLower(SHA256.HashData(payload2));
            var upload2 = await CallJsonToolAsync(client, "upload_blob", new Dictionary<string, object?>
            {
                ["contentBase64"] = "data:application/octet-stream;base64," + Convert.ToBase64String(payload2),
                ["sceneId"] = secondScene.SceneId.ToString("D")
            });
            Check(upload2["blobId"]?.GetValue<string>() == expectedHash2, "Data URI upload_blob hash mismatch.");
            var diskBlobPath = Path.Combine(scenes.GetSceneDirectory(secondScene.SceneId), "Blobs", expectedHash2[..2], expectedHash2);
            Check(File.Exists(diskBlobPath) && File.ReadAllBytes(diskBlobPath).SequenceEqual(payload2), "Uploaded blob bytes on disk mismatch.");

            // Invalid Base64
            var badBase64 = await client.CallToolAsync("upload_blob", new Dictionary<string, object?>
            {
                ["contentBase64"] = "not-valid-base64!!!"
            });
            Check(badBase64.IsError == true, "Invalid base64 must fail.");

            // Count existing blobs in active scene before screenshots
            var activeBlobsDir = Path.Combine(scenes.GetSceneDirectory(scenes.ActiveSceneId), "Blobs");
            var initialBlobCount = Directory.Exists(activeBlobsDir)
                ? Directory.GetFiles(activeBlobsDir, "*", SearchOption.AllDirectories).Length
                : 0;

            // Default screenshot uses current logical resolution (1920x1080)
            var defaultShot = await CallToolWithDrainAsync(window, () =>
                client.CallToolAsync("get_screenshot"));
            Check(defaultShot.IsError != true, "Default get_screenshot failed.");
            var imgBlock = defaultShot.Content.OfType<ImageContentBlock>().Single();
            var metaBlock = JsonNode.Parse(defaultShot.Content.OfType<TextContentBlock>().Single().Text)!;
            Check(imgBlock.MimeType == "image/png", "Screenshot ImageContentBlock MIME type mismatch.");
            var pngMagic = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
            Check(imgBlock.DecodedData.Span[..8].SequenceEqual(pngMagic), "Screenshot did not contain valid PNG header.");
            var capture = host.Services.GetRequiredService<IAgentToolProvider>().GetTools().Single(tool => tool.Name == "get_screenshot");
            var contents = await RunWithDispatcherDrainAsync(window, () => capture.InvokeAsync().AsTask());
            Check(contents is IEnumerable<AIContent> blocks && blocks.OfType<DataContent>().Single().MediaType == "image/png" &&
                  blocks.OfType<TextContent>().Any(), "Agent screenshot lost image or metadata.");
            Check(metaBlock["logicalWidth"]?.GetValue<int>() == 1920 && metaBlock["logicalHeight"]?.GetValue<int>() == 1080, "Default logical resolution mismatch.");
            Check(metaBlock["pixelWidth"]?.GetValue<int>() == 1920 && metaBlock["pixelHeight"]?.GetValue<int>() == 1080, "Default pixel resolution mismatch.");

            // Custom logical resolution > 1920 scales output pixels proportionally to max edge 1920
            var wideShot = await CallToolWithDrainAsync(window, () =>
                client.CallToolAsync("get_screenshot", new Dictionary<string, object?>
                {
                    ["width"] = 3840,
                    ["height"] = 2160
                }));
            Check(wideShot.IsError != true, "Custom 3840x2160 screenshot failed.");
            var wideMeta = JsonNode.Parse(wideShot.Content.OfType<TextContentBlock>().Single().Text)!;
            Check(wideMeta["logicalWidth"]?.GetValue<int>() == 3840 && wideMeta["logicalHeight"]?.GetValue<int>() == 2160, "Custom logical resolution metadata mismatch.");
            Check(wideMeta["pixelWidth"]?.GetValue<int>() == 1920 && wideMeta["pixelHeight"]?.GetValue<int>() == 1080, "Scaled pixel resolution mismatch.");

            // Custom portrait logical resolution
            var portraitShot = await CallToolWithDrainAsync(window, () =>
                client.CallToolAsync("get_screenshot", new Dictionary<string, object?>
                {
                    ["width"] = 1080,
                    ["height"] = 1920
                }));
            Check(portraitShot.IsError != true, "Custom portrait screenshot failed.");
            var portraitMeta = JsonNode.Parse(portraitShot.Content.OfType<TextContentBlock>().Single().Text)!;
            Check(portraitMeta["logicalWidth"]?.GetValue<int>() == 1080 && portraitMeta["logicalHeight"]?.GetValue<int>() == 1920, "Portrait logical resolution mismatch.");
            Check(portraitMeta["pixelWidth"]?.GetValue<int>() == 1080 && portraitMeta["pixelHeight"]?.GetValue<int>() == 1920, "Portrait pixel resolution mismatch.");

            // Verify Blobs/ untouched by screenshots
            var finalBlobCount = Directory.Exists(activeBlobsDir)
                ? Directory.GetFiles(activeBlobsDir, "*", SearchOption.AllDirectories).Length
                : 0;
            Check(finalBlobCount == initialBlobCount, "get_screenshot must not write into Blobs/.");

            // Validation errors: single dimension and out-of-range
            var singleDim = await client.CallToolAsync("get_screenshot", new Dictionary<string, object?> { ["width"] = 800 });
            Check(singleDim.IsError == true, "Providing width without height must fail.");

            var outOfRange = await client.CallToolAsync("get_screenshot", new Dictionary<string, object?> { ["width"] = 32, ["height"] = 800 });
            Check(outOfRange.IsError == true, "Dimension below 64 must fail.");
        });
    }

    private sealed class InvocationScope
    {
        public Guid Id { get; } = Guid.NewGuid();
    }

    private sealed class PluginTools(InvocationScope scope, TaskCompletionSource started)
    {
        [McpServerTool(Name = "plugin_echo", ReadOnly = true, UseStructuredContent = true)]
        public EchoResult Echo(int value) => value >= 0
            ? new(value, scope.Id)
            : throw new InvalidOperationException("private plugin details");

        [McpServerTool(Name = "plugin_wait")]
        public async Task WaitAsync(CancellationToken token)
        {
            started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
        }

        [McpServerTool(Name = "get_app_version")]
        public static string Duplicate() => "wrong";
    }

    private sealed record EchoResult(int Value, Guid Scope);

    private static IHost BuildFullMcpHost(
        IHttpQueueController queueController,
        LocalHttpOptions endpointOptions,
        Action<IServiceCollection>? configureExtra = null)
    {
        AutoJsonPolymorphicRegistrationHelper.DiscoverAndRegisterForAssembly(typeof(SceneSettings).Assembly);
        AutoJsonPolymorphicRegistrationHelper.DiscoverAndRegisterForAssembly(typeof(App).Assembly);

        var builder = new HostBuilder()
            .ConfigureServices(services =>
            {
                services.AddSingleton<IHostLifetime, UwpHostLifetime>();
                services.AddSingleton(provider => new SettingsService(
                    provider.GetRequiredService<ILogger<SettingsService>>(),
                    SettingsPath));
                services.AddSingleton(provider => new SceneService(
                    provider.GetRequiredService<SettingsService>(),
                    provider.GetRequiredService<ILogger<SceneService>>(),
                    ApplicationData.Current.LocalFolder.Path));
                services.AddSingleton<ISceneService>(provider => provider.GetRequiredService<SceneService>());
                services.AddSingleton<ISceneBlobStorageService, SceneBlobStorageService>();
                services.AddSingleton(TimeProvider.System);
                services.AddSingleton<FontCatalogService>();
                services.AddSingleton<IPrimaryDisplayService, WindowsPrimaryDisplayService>();
                services.AddTransient<SceneEditorViewModel>();
                services.AddSingleton<ComponentRegistryService>();
                services.AddSingleton<FeatureRegistryService>();
                services.AddSingleton<IRulesetService, RulesetService>();

                // Compiled components
                services.AddComponent<TextComponent, GeneratedComponentSettingsControl>();
                services.AddComponent<ClockComponent, ClockSettingsControl>();
                services.AddComponent<DateComponent, DateSettingsControl>();
                services.AddComponent<ContainerComponent, ContainerSettingsControl>();
                services.AddComponent<SystemStatusComponent>();

                // Metadata registrations for Win2D/WebView2/Media/Weather components excluded from headless test csproj
                services.AddSingleton(new ComponentRegisterInfo("omls.components.audioSpectrum", "音频频谱", "", typeof(StubComponent), typeof(AudioSpectrumComponentSettings), null, false));
                services.AddSingleton(new ComponentRegisterInfo("omls.components.webView2", "网页（WebView2）", "", typeof(StubComponent), typeof(WebView2ComponentSettings), null, false));
                services.AddSingleton(new ComponentRegisterInfo("omls.components.media", "媒体", "", typeof(StubComponent), typeof(MediaComponentSettings), null, false));
                services.AddSingleton(new ComponentRegisterInfo("omls.components.mediaText", "媒体文本", "", typeof(StubComponent), typeof(MediaTextComponentSettings), null, false));
                services.AddSingleton(new ComponentRegisterInfo("omls.components.mediaController", "媒体控制按钮", "", typeof(StubComponent), typeof(MediaControllerComponentSettings), null, false));
                services.AddSingleton(new ComponentRegisterInfo("omls.components.mediaCover", "媒体封面", "", typeof(StubComponent), typeof(MediaCoverComponentSettings), null, false));
                services.AddSingleton(new ComponentRegisterInfo("omls.components.mediaProgress", "媒体进度条", "", typeof(StubComponent), typeof(MediaProgressComponentSettings), null, false));
                services.AddSingleton(new ComponentRegisterInfo("omls.components.weather", "天气简报", "", typeof(StubComponent), typeof(WeatherComponentSettings), null, false));

                // All 14 features
                services.AddFeature<HideByRulesFeature>();
                services.AddFeature<LayoutFeature, LayoutSettingsControl>();
                services.AddFeature<GridLayoutFeature, GridLayoutSettingsControl>();
                services.AddFeature<TransformFeature, TransformSettingsControl>();
                services.AddFeature<ParallaxFeature, ParallaxSettingsControl>();
                services.AddFeature<BackgroundFeature, BackgroundSettingsControl>();
                services.AddFeature<BorderFeature, BorderSettingsControl>();
                services.AddFeature<StrokeFeature, StrokeSettingsControl>();
                services.AddFeature<ShadowFeature, ShadowSettingsControl>();
                services.AddFeature<OpacityFeature, OpacitySettingsControl>();
                services.AddFeature<ForegroundFeature, ForegroundSettingsControl>();
                services.AddFeature<ThemeFeature, ThemeSettingsControl>();
                services.AddFeature<TextFeature, TextFeatureSettingsControl>();
                services.AddFeature<FontFeature, FontSettingsControl>();

                // All built-in rules
                services.AddRule<CurrentWeatherRuleSettings>(BuiltinRules.WeatherId, "当前天气是");
                services.AddRule<RainTimeRuleSettings>(BuiltinRules.RainId, "距离降水开始/结束还剩");
                services.AddRule(BuiltinRules.HasSessionId, "有媒体会话时");
                services.AddRule(BuiltinRules.PlayingId, "有媒体正在播放");
                services.AddRule<MediaFieldRuleSettings>(BuiltinRules.FieldId, "媒体字段是");

                services.AddSingleton<SceneEditorSessionService>();
                services.AddSingleton<ISceneEditorSessionService>(provider => provider.GetRequiredService<SceneEditorSessionService>());
                services.AddSingleton<McpSchemaExporter>();
                services.AddSingleton<ScriptService>();
                services.AddSingleton<IScriptService>(provider => provider.GetRequiredService<ScriptService>());
                services.AddSingleton(endpointOptions);
                services.AddSingleton(queueController);
                services.AddLocalHttpServer().AddMcpServerFoundation()
                    .AddMcpTools<AppInfoMcpTools>()
                    .AddMcpTools<SceneRegistryMcpTools>()
                    .AddMcpTools<SceneSchemaMcpTools>()
                    .AddMcpTools<SceneScriptMcpTools>()
                    .AddMcpTools<SceneBlobMcpTools>()
                    .AddMcpTools<SceneScreenshotMcpTools>();

                configureExtra?.Invoke(services);
            });

        return builder.Build();
    }

    private static async Task StartMcpHostAsync(IHost host)
    {
        IAppHost.Host = host;
        var settingsService = host.Services.GetRequiredService<SettingsService>();
        await settingsService.LoadSettingsAsync();
        host.Services.GetRequiredService<ISceneService>().Initialize();
        await host.StartAsync();

        var httpServer = host.Services.GetRequiredService<LocalHttpServer>();
        settingsService.Settings.EnableMcpServer = true;
        httpServer.NotifyDesktopActivated();
        await httpServer.WaitForPendingWorkAsync();
        Check(httpServer.State == LocalHttpServerState.Running, $"Expected MCP Running state, got {httpServer.State}: {httpServer.LastError}");
    }

    private static Task<McpClient> CreateSdkClientAsync(HttpClient httpClient, int port)
    {
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions
            {
                Endpoint = new Uri($"http://localhost:{port}/omls/mcp"),
                TransportMode = HttpTransportMode.StreamableHttp
            },
            httpClient,
            ownsHttpClient: false);
        return McpClient.CreateAsync(transport);
    }

    private static async Task<JsonNode> CallJsonToolAsync(
        McpClient client,
        string name,
        IReadOnlyDictionary<string, object?>? args = null)
    {
        var result = args is null
            ? await client.CallToolAsync(name)
            : await client.CallToolAsync(name, args);
        var text = result.Content.OfType<TextContentBlock>().FirstOrDefault()?.Text;
        Check(!string.IsNullOrWhiteSpace(text), $"Tool '{name}' returned empty text content.");
        Check(result.IsError != true, $"Tool '{name}' failed unexpectedly: {text}");
        return JsonNode.Parse(text!)!;
    }

    private static Task<CallToolResult> CallToolWithDrainAsync(
        Window window,
        Func<ValueTask<CallToolResult>> operation) =>
        RunWithDispatcherDrainAsync(window, () => operation().AsTask());

    private static Task<T> RunWithDispatcherDrainAsync<T>(Window window, Func<Task<T>> operation)
    {
        var previousWindow = Window.Current;
        Window.Current = window;
        try
        {
            var task = operation();
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            while (!task.IsCompleted)
            {
                window.Dispatcher.Drain();
                if (stopwatch.Elapsed > TimeSpan.FromSeconds(15))
                {
                    throw new TimeoutException("Timed out waiting for async operation while draining UI dispatcher.");
                }

                Thread.Sleep(2);
            }

            window.Dispatcher.Drain();
            return Task.FromResult(task.GetAwaiter().GetResult());
        }
        finally
        {
            Window.Current = previousWindow;
        }
    }

    private sealed class FakeEditorSessionHandle(SceneEditorViewModel viewModel, CoreDispatcher dispatcher)
        : ISceneEditorSessionHandle
    {
        private static readonly byte[] MinimalPngBytes =
        [
            0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
            0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52
        ];

        public SceneEditorViewModel ViewModel => viewModel;

        public CoreDispatcher Dispatcher => dispatcher;

        public SceneCanvasResolutionInfo GetCurrentLogicalResolution()
        {
            var size = viewModel.LogicalCanvasSize;
            return size is { Width: > 0, Height: > 0 } resolvedSize
                ? new SceneCanvasResolutionInfo((int)Math.Round(resolvedSize.Width), (int)Math.Round(resolvedSize.Height), "screen")
                : new SceneCanvasResolutionInfo(1920, 1080, "fit");
        }

        public Task<SceneScreenshotData> CaptureScreenshotAsync(
            Guid? sceneId,
            int? logicalWidth,
            int? logicalHeight,
            CancellationToken cancellationToken)
        {
            var targetId = sceneId ?? viewModel.Scene?.SceneId
                ?? throw new InvalidOperationException("No active scene.");
            var res = GetCurrentLogicalResolution();
            var w = logicalWidth ?? res.Width;
            var h = logicalHeight ?? res.Height;
            var (pw, ph) = SceneEditorSessionService.ComputeScreenshotOutputDimensions(w, h);
            return Task.FromResult(new SceneScreenshotData(targetId, MinimalPngBytes, w, h, pw, ph));
        }
    }

    private sealed class StubComponent : ComponentBase<StubSettings>;

    private sealed class StubSettings : IComponentSettings;

    private sealed class PluginAnnotatedSample
    {
        public string Label { get; set; } = "default-plugin";

        [SchemaAnnotation("插件自定义阈值说明", Minimum = 1, Maximum = 99, Unit = "ms")]
        public int Threshold { get; set; } = 10;
    }

    private sealed class PluginExtensionApi
    {
        public string Echo(string input) => $"echo:{input}";
    }

    private sealed class TestScriptContributor : IScriptHostContributor
    {
        public void Configure(IScriptHostBuilder builder)
        {
            builder.AddOmlsExtension("contributorExt", _ => new { Tag = "contrib-v1" });
        }
    }
}
