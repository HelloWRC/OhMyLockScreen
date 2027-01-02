using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using OhMyLockScreen.Core;
using OhMyLockScreen.Helpers.UI;
using OhMyLockScreen.Models.Display;
using OhMyLockScreen.Services;
using OhMyLockScreen.Services.Display;
using OhMyLockScreen.Services.LockScreenProvider;
using OhMyLockScreen.Services.Scene;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using OhMyLockScreen.ViewModels;
using OhMyLockScreen.Views;
using Windows.Storage;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

internal static class MultiMonitorBindingTests
{
    internal sealed class FakeDisplayTopologyService : IDisplayTopologyService
    {
        private IReadOnlyList<DisplayMonitorInfo> _monitors;

        public FakeDisplayTopologyService(params DisplayMonitorInfo[] monitors)
        {
            _monitors = monitors;
        }

        public event EventHandler? TopologyChanged;

        public int Reads { get; private set; }

        public IReadOnlyList<DisplayMonitorInfo> GetMonitors()
        {
            Reads++;
            return _monitors;
        }

        public void SetMonitors(params DisplayMonitorInfo[] monitors)
        {
            _monitors = monitors;
            TopologyChanged?.Invoke(this, EventArgs.Empty);
        }

        public void Refresh() => TopologyChanged?.Invoke(this, EventArgs.Empty);
    }

    internal static void Run(Action<string, Action> run)
    {
        run("MonitorIdentityMatcher preserves bindings across GDI display renumbering, identical dual models, port swaps, and EDID parsing", () =>
        {
            var monitorA = CreateMonitor(
                deviceName: @"\\.\DISPLAY1",
                index: 1,
                friendlyName: "G27H7Pro",
                isPrimary: true,
                left: 2560, top: 0, width: 3840, height: 2160,
                devicePath: @"\\?\DISPLAY#HKO2701#5&1111&0&UID4352#{E6F07B5F-EE97-4A90-B076-33F57BF4EAA7}",
                manufacturer: 0x22F0, product: 0x2701, serial: "SN-AAA-001");

            var monitorB = CreateMonitor(
                deviceName: @"\\.\DISPLAY2",
                index: 2,
                friendlyName: "G27H7Pro",
                isPrimary: false,
                left: 0, top: 0, width: 2560, height: 1600,
                devicePath: @"\\?\DISPLAY#HKO2701#5&1111&0&UID4356#{E6F07B5F-EE97-4A90-B076-33F57BF4EAA7}",
                manufacturer: 0x22F0, product: 0x2701, serial: "SN-BBB-002");

            var storedBindings = new[]
            {
                new MonitorSceneBinding { Monitor = monitorA.Identity.Clone(), SceneId = Guid.NewGuid() },
                new MonitorSceneBinding { Monitor = monitorB.Identity.Clone(), SceneId = Guid.NewGuid() }
            };

            // 1. After reboot, GDI numbers swap (DISPLAY1 <-> DISPLAY2), DevicePath stays stable -> exact match.
            var swappedA = monitorA with { DeviceName = @"\\.\DISPLAY2", DisplayIndex = 2 };
            var swappedB = monitorB with { DeviceName = @"\\.\DISPLAY1", DisplayIndex = 1 };
            var swappedMatches = MonitorIdentityMatcher.Match([swappedB, swappedA], storedBindings, static b => b.Monitor);
            Check(swappedMatches.Count == 2, "Expected both identical monitors to match after GDI swap.");
            Check(swappedMatches[0].ItemIndex == 1 && swappedMatches[0].Tier == MonitorMatchTier.ExactDevicePath,
                "Monitor B should still match binding 1 via Tier 1 DevicePath.");
            Check(swappedMatches[1].ItemIndex == 0 && swappedMatches[1].Tier == MonitorMatchTier.ExactDevicePath,
                "Monitor A should still match binding 0 via Tier 1 DevicePath.");

            // 2. Replugging Monitor A into a different GPU port (UID changes) -> Tier 2a EDID serial recovers accurately without colliding with identical Monitor B.
            var movedA = monitorA with
            {
                Identity = new MonitorIdentity
                {
                    DevicePath = @"\\?\DISPLAY#HKO2701#5&9999&0&UID9999#{E6F07B5F-EE97-4A90-B076-33F57BF4EAA7}",
                    EdidManufacturerId = 0x22F0,
                    EdidProductCodeId = 0x2701,
                    EdidSerialNumber = "SN-AAA-001",
                    FriendlyName = "G27H7Pro",
                    LastKnownWidth = 3840,
                    LastKnownHeight = 2160
                }
            };
            var portSwapMatches = MonitorIdentityMatcher.Match([movedA, monitorB], storedBindings, static b => b.Monitor);
            Check(portSwapMatches[1].ItemIndex == 1 && portSwapMatches[1].Tier == MonitorMatchTier.ExactDevicePath,
                "Unmoved Monitor B should claim binding 1 on Tier 1 first.");
            Check(portSwapMatches[0].ItemIndex == 0 && portSwapMatches[0].Tier == MonitorMatchTier.EdidSerial,
                "Port-moved Monitor A should recover binding 0 via Tier 2a EDID serial.");

            // 3. Monitor without EDID serial moved to another port -> Tier 2b EDID model + friendly name.
            var noSerialMonitor = CreateMonitor(
                deviceName: @"\\.\DISPLAY3",
                index: 3,
                friendlyName: "MNG007DA5-3",
                isPrimary: false,
                left: 0, top: 0, width: 2560, height: 1600,
                devicePath: @"\\?\DISPLAY#CSO1600#4&1000&0&UID256#{E6F07B5F-EE97-4A90-B076-33F57BF4EAA7}",
                manufacturer: 0x0E6F, product: 0x1600, serial: null);
            var noSerialMoved = noSerialMonitor with
            {
                Identity = noSerialMonitor.Identity.Clone()
            };
            noSerialMoved.Identity.DevicePath = @"\\?\DISPLAY#CSO1600#4&2000&0&UID512#{E6F07B5F-EE97-4A90-B076-33F57BF4EAA7}";
            var tier2bMatches = MonitorIdentityMatcher.Match(
                [noSerialMoved],
                [new MonitorSceneBinding { Monitor = noSerialMonitor.Identity.Clone(), SceneId = Guid.NewGuid() }],
                static b => b.Monitor);
            Check(tier2bMatches[0].Tier == MonitorMatchTier.EdidModelAndName,
                "Monitor without serial should match via Tier 2b EDID model + name after port change.");

            // 4. Virtual monitor without DevicePath or EDID -> Tier 3 fallback.
            var virtualMonitor = CreateMonitor(
                deviceName: @"\\.\DISPLAY4",
                index: 4,
                friendlyName: "RDP Display",
                isPrimary: false,
                left: 0, top: 0, width: 1920, height: 1080,
                devicePath: "",
                manufacturer: 0, product: 0, serial: null);
            var tier3Matches = MonitorIdentityMatcher.Match(
                [virtualMonitor],
                [new MonitorSceneBinding { Monitor = virtualMonitor.Identity.Clone(), SceneId = Guid.NewGuid() }],
                static b => b.Monitor);
            Check(tier3Matches[0].Tier == MonitorMatchTier.FallbackMetadata,
                "Virtual display without EDID or DevicePath should match via Tier 3 fallback.");

            // 5. EDID 128-byte serial parsing (0xFF ASCII descriptor & numeric fallback).
            var edidWithAscii = new byte[128];
            edidWithAscii[54] = 0x00;
            edidWithAscii[55] = 0x00;
            edidWithAscii[56] = 0x00;
            edidWithAscii[57] = 0xFF;
            Encoding.ASCII.GetBytes("ABC123456\n").CopyTo(edidWithAscii, 59);
            Check(MonitorIdentityMatcher.ParseEdidSerialNumber(edidWithAscii) == "ABC123456",
                "Failed to extract ASCII serial from 0xFF EDID descriptor.");

            var edidWithNumeric = new byte[128];
            edidWithNumeric[12] = 0x78;
            edidWithNumeric[13] = 0x56;
            edidWithNumeric[14] = 0x34;
            edidWithNumeric[15] = 0x12;
            Check(MonitorIdentityMatcher.ParseEdidSerialNumber(edidWithNumeric) == "EDID:12345678",
                "Failed to extract little-endian numeric serial from EDID header.");
        });

        run("MonitorSceneBindingService defaults secondary monitors to blank, enforces primary protection, heals identities, and preserves bindings across single-monitor undock", () =>
        {
            var dataPath = ApplicationData.Current.LocalFolder.Path;
            var settingsPath = Path.Combine(dataPath, "Settings.json");
            using var settings = new SettingsService(NullLogger<SettingsService>.Instance, settingsPath);
            settings.ReloadSettings();
            using var scenes = new SceneService(settings, NullLogger<SceneService>.Instance, dataPath);
            scenes.Initialize();

            var scene1 = scenes.GetScenes()[0];
            var scene2 = scenes.Create("副屏场景");
            var scene3 = scenes.Create("主屏新场景");

            var primary = CreateMonitor(@"\\.\DISPLAY1", 1, "G27H7Pro", true, 2560, 0, 3840, 2160,
                @"\\?\DISPLAY#HKO2701#UID1", 0x22F0, 0x2701, "SN-PRIMARY");
            var secondary = CreateMonitor(@"\\.\DISPLAY2", 2, "MNG007DA5-3", false, 0, 0, 2560, 1600,
                @"\\?\DISPLAY#CSO1600#UID2", 0x0E6F, 0x1600, "SN-SECOND");

            // Single monitor initially.
            var topology = new FakeDisplayTopologyService(primary);
            using var bindingService = new MonitorSceneBindingService(settings, scenes, topology);

            Check(!bindingService.IsMultiMonitorMode, "Single monitor should not enable multi-monitor mode.");
            Check(bindingService.ResolvePrimarySceneId() == scene1.Id, "Single monitor primary should use ActiveSceneId.");
            Check(!bindingService.HasAnyConfiguredSecondaryBinding(), "Single monitor should report no secondary binding.");

            // Connect secondary monitor -> multi-monitor activates; secondary defaults to null!
            topology.SetMonitors(primary, secondary);
            Check(bindingService.IsMultiMonitorMode, "Two monitors should enable multi-monitor mode.");
            Check(bindingService.ResolveSceneId(primary) == scene1.Id, "Unbound primary should fall back to ActiveSceneId.");
            Check(bindingService.ResolveSceneId(secondary) == null, "Secondary monitor must default to no scene (null).");
            Check(!bindingService.HasAnyConfiguredSecondaryBinding(), "Default unbound secondary should not require secondary island.");

            // Primary monitor cannot be cleared.
            var primaryClearRejected = false;
            try
            {
                bindingService.ClearMonitorScene(primary);
            }
            catch (InvalidOperationException)
            {
                primaryClearRejected = true;
            }
            Check(primaryClearRejected, "Clearing primary monitor scene must throw InvalidOperationException.");

            // Bind secondary monitor to scene2 and primary monitor to scene3.
            bindingService.SetMonitorScene(secondary, scene2.SceneId);
            bindingService.SetMonitorScene(primary, scene3.SceneId);
            Check(bindingService.ResolveSceneId(secondary) == scene2.SceneId, "Secondary monitor should resolve to bound scene2.");
            Check(bindingService.ResolveSceneId(primary) == scene3.SceneId, "Primary monitor should resolve to bound scene3.");
            Check(scenes.ActiveSceneId == scene3.SceneId, "Updating primary monitor binding should keep ActiveSceneId in sync.");
            Check(bindingService.HasAnyConfiguredSecondaryBinding(), "Bound secondary monitor should require secondary island.");

            // Undock (back to single monitor) then re-dock -> secondary binding is preserved!
            topology.SetMonitors(primary);
            Check(!bindingService.IsMultiMonitorMode, "Undocked single monitor should disable multi-monitor mode.");
            topology.SetMonitors(primary, secondary);
            Check(bindingService.ResolveSceneId(secondary) == scene2.SceneId, "Reconnecting secondary monitor must restore its bound scene.");

            // Reload settings from disk -> bindings survive persistence round-trip.
            settings.ReloadSettings();
            Check(bindingService.ResolveSceneId(primary) == scene3.SceneId
                && bindingService.ResolveSceneId(secondary) == scene2.SceneId,
                "Bindings should persist and reload cleanly from Settings.json.");

            // Move secondary to a new GPU port -> Tier 2a matches and heals stored DevicePath.
            var secondaryMovedPort = secondary with
            {
                Identity = new MonitorIdentity
                {
                    DevicePath = @"\\?\DISPLAY#CSO1600#UID99",
                    EdidManufacturerId = 0x0E6F,
                    EdidProductCodeId = 0x1600,
                    EdidSerialNumber = "SN-SECOND",
                    FriendlyName = "MNG007DA5-3",
                    LastKnownWidth = 2560,
                    LastKnownHeight = 1600
                }
            };
            topology.SetMonitors(primary, secondaryMovedPort);
            Check(bindingService.ResolveSceneId(secondaryMovedPort) == scene2.SceneId,
                "Secondary monitor moved to a new port should retain its scene via EDID serial.");
            Check(settings.Settings.MonitorSceneBindings.Any(b => b.Monitor.DevicePath == @"\\?\DISPLAY#CSO1600#UID99"),
                "Writable binding service should heal stored DevicePath after Tier 2 match.");

            // Clear secondary monitor scene -> returns to null.
            bindingService.ClearMonitorScene(secondaryMovedPort);
            Check(bindingService.ResolveSceneId(secondaryMovedPort) == null, "Cleared secondary monitor should resolve to null.");
        });

        run("MonitorSceneBindingService saves, loads, overwrites, and deletes named binding profiles cleanly", () =>
        {
            var dataPath = ApplicationData.Current.LocalFolder.Path;
            var settingsPath = Path.Combine(dataPath, "Settings.json");
            using var settings = new SettingsService(NullLogger<SettingsService>.Instance, settingsPath);
            settings.ReloadSettings();
            using var scenes = new SceneService(settings, NullLogger<SceneService>.Instance, dataPath);
            scenes.Initialize();

            var sceneA = scenes.GetScenes()[0];
            var sceneB = scenes.Create("场景 B");
            var sceneC = scenes.Create("场景 C");

            var primary = CreateMonitor(@"\\.\DISPLAY1", 1, "Main4K", true, 0, 0, 3840, 2160,
                @"\\?\DISPLAY#MAIN#UID1", 0x1111, 0x0001, "SN-1");
            var secondary = CreateMonitor(@"\\.\DISPLAY2", 2, "Side2K", false, 3840, 0, 2560, 1440,
                @"\\?\DISPLAY#SIDE#UID2", 0x2222, 0x0002, "SN-2");

            var topology = new FakeDisplayTopologyService(primary, secondary);
            using var bindingService = new MonitorSceneBindingService(settings, scenes, topology);

            // Save profile "仅主屏" (primary = sceneA, secondary = null).
            var primaryOnlyProfile = bindingService.SaveProfile("仅主屏");
            Check(bindingService.GetProfiles().Count == 1, "Should have 1 saved profile.");

            // Bind dual scenes and save profile "双屏工作".
            bindingService.SetMonitorScene(primary, sceneB.SceneId);
            bindingService.SetMonitorScene(secondary, sceneC.SceneId);
            var dualProfile = bindingService.SaveProfile("双屏工作");
            Check(bindingService.GetProfiles().Count == 2, "Should have 2 saved profiles.");

            // Load "仅主屏" -> primary becomes sceneA AND secondary is explicitly cleared to null!
            var loadPrimaryOnly = bindingService.LoadProfile(primaryOnlyProfile.Id);
            Check(loadPrimaryOnly.MissingSceneCount == 0, "Primary-only profile should have no missing scenes.");
            Check(bindingService.ResolveSceneId(primary) == sceneA.Id, "Primary should restore sceneA.");
            Check(bindingService.ResolveSceneId(secondary) == null, "Loading primary-only profile must clear secondary monitor.");

            // Delete sceneC (currently unbound), then load "双屏工作" -> primary becomes sceneB, secondary stays null, MissingSceneCount == 1.
            scenes.Delete(sceneC.SceneId);
            var loadDualWithMissing = bindingService.LoadProfile(dualProfile.Id);
            Check(loadDualWithMissing.MissingSceneCount == 1, "Deleted sceneC should be counted as missing.");
            Check(bindingService.ResolveSceneId(primary) == sceneB.SceneId, "Valid primary scene in profile should still apply.");
            Check(bindingService.ResolveSceneId(secondary) == null, "Missing secondary scene in profile should resolve to null.");

            // Overwrite existing profile by name and persist across reload.
            bindingService.SaveProfile("双屏工作");
            settings.ReloadSettings();
            Check(bindingService.GetProfiles().Count == 2, "Overwriting profile by name should not create duplicates.");

            // Delete profile.
            bindingService.DeleteProfile(primaryOnlyProfile.Id);
            Check(bindingService.GetProfiles().Count == 1 && bindingService.GetProfiles()[0].Id == dualProfile.Id,
                "Deleting profile should remove only the target profile.");
        });

        run("MonitorTopologyLayout preserves aspect ratios, relative geometry, and non-overlapping bounds", () =>
        {
            var leftMonitor = CreateMonitor(@"\\.\DISPLAY2", 2, "MNG007DA5-3", false, -2560, 280, 2560, 1600,
                @"\\?\DISPLAY#L#UID2", 1, 2, null);
            var rightMonitor = CreateMonitor(@"\\.\DISPLAY1", 1, "G27H7Pro", true, 0, 0, 3840, 2160,
                @"\\?\DISPLAY#R#UID1", 3, 4, null);

            var layouts = MonitorTopologyLayout.Calculate([leftMonitor, rightMonitor], 600, 220, gap: 6, padding: 8);
            Check(layouts.Count == 2, "Expected two layout rects.");

            var l = layouts[0];
            var r = layouts[1];
            Check(l.Left >= 0 && l.Top >= 0 && l.Left + l.Width <= 600 && l.Top + l.Height <= 220,
                "Left monitor tile exceeded container bounds.");
            Check(r.Left >= 0 && r.Top >= 0 && r.Left + r.Width <= 600 && r.Top + r.Height <= 220,
                "Right monitor tile exceeded container bounds.");
            Check(l.Left + l.Width < r.Left, "Left and right monitor tiles should stay separated without overlap.");
            Check(r.Width > l.Width && r.Height > l.Height, "3840x2160 monitor should render larger than 2560x1600 monitor.");
        });

        run("SceneManagerViewModel integrates multi-monitor selection, card badges, delete rules, and profile actions", () =>
        {
            var dataPath = ApplicationData.Current.LocalFolder.Path;
            var settingsPath = Path.Combine(dataPath, "Settings.json");
            using var settings = new SettingsService(NullLogger<SettingsService>.Instance, settingsPath);
            settings.ReloadSettings();
            using var scenes = new SceneService(settings, NullLogger<SceneService>.Instance, dataPath);
            scenes.Initialize();
            var blobs = new SceneBlobStorageService(scenes);

            var scene1 = scenes.GetScenes()[0];
            var scene2 = scenes.Create("副屏专属");

            var primary = CreateMonitor(@"\\.\DISPLAY1", 1, "Main4K", true, 0, 0, 3840, 2160,
                @"\\?\DISPLAY#MAIN#UID1", 0x1111, 0x0001, "SN-1");
            var secondary = CreateMonitor(@"\\.\DISPLAY2", 2, "Side2K", false, 3840, 0, 2560, 1440,
                @"\\?\DISPLAY#SIDE#UID2", 0x2222, 0x0002, "SN-2");

            var topology = new FakeDisplayTopologyService(primary, secondary);
            using var bindingService = new MonitorSceneBindingService(settings, scenes, topology);
            var vm = new SceneManagerViewModel(scenes, blobs, topology, bindingService);
            vm.RefreshScenes();

            Check(vm.IsMultiMonitorMode && vm.Monitors.Count == 2, "ViewModel should detect 2 monitors.");
            Check(vm.SelectedMonitor?.IsPrimary == true, "Primary monitor should be selected by default.");
            Check(!vm.CanRemoveSelectedMonitorScene, "Primary monitor cannot remove its scene.");
            Check(vm.SelectedMonitorButtonText == "显示器 1", "Button text should show selected monitor 1.");

            var card1 = vm.FilteredScenes.Single(c => c.Id == scene1.Id);
            var card2 = vm.FilteredScenes.Single(c => c.Id == scene2.SceneId);
            Check(card1.IsActive && !card1.CanDelete && card1.AssignedMonitorBadgeText == "显示器 1",
                "Primary scene card should be active, delete-protected, and badged for Monitor 1.");
            Check(!card2.IsActive && card2.CanDelete && string.IsNullOrEmpty(card2.AssignedMonitorBadgeText),
                "Unbound scene card should be inactive, deletable, and unbadged.");

            // Select secondary monitor -> no scene active yet, toolbar preview still previews all monitors, SetActive assigns scene2 only to Monitor 2!
            var secondaryTile = vm.Monitors.Single(m => !m.IsPrimary);
            vm.SelectMonitor(secondaryTile);
            Check(vm.SelectedMonitorButtonText == "显示器 2", "Button text should switch to Monitor 2.");
            Check(vm.CanPreviewTargetScene && vm.PreviewButtonTooltip == "预览所有显示器上的锁屏",
                "Toolbar preview should stay enabled in multi-monitor mode to preview all monitors.");
            Check(!card1.IsActive && !card2.IsActive, "No card should be highlighted when Monitor 2 has no scene.");
            Check(card2.SetActiveActionText == "应用到显示器 2", "Context action label should target Monitor 2.");

            vm.SetActive(scene2.SceneId);
            Check(vm.CanRemoveSelectedMonitorScene && vm.CanPreviewTargetScene,
                "Bound secondary monitor should allow removing its scene and previewing.");
            Check(card2.IsActive && card2.CanDelete && card2.AssignedMonitorBadgeText == "显示器 2",
                "Secondary-bound scene should be highlighted for Monitor 2, badged, and still deletable.");
            Check(!card1.IsActive && !card1.CanDelete && card1.AssignedMonitorBadgeText == "显示器 1",
                "Primary scene should remain protected and badged for Monitor 1.");

            // Deleting secondary-only bound scene unbinds Monitor 2 cleanly.
            vm.DeleteScene(scene2.SceneId);
            Check(bindingService.ResolveSceneId(secondary) == null && !vm.CanRemoveSelectedMonitorScene,
                "Deleting secondary-only scene should automatically unbind Monitor 2.");
        });

        run("A monitor query during display debounce cannot consume the pending topology notification", () =>
        {
            using var fixture = new IslandFixture();
            using var topology = new WindowsDisplayTopologyService();
            try
            {
                DisplayTopologyNative.Monitors = [fixture.Primary];
                topology.GetMonitors();
                var notifications = 0;
                topology.TopologyChanged += (_, _) => notifications++;
                DisplayTopologyNative.Monitors = [fixture.Primary, fixture.Secondary];
                Check(topology.GetMonitors().Count == 2, "The synchronous monitor read was stale.");
                topology.Refresh();
                topology.Refresh();
                Check(notifications == 1, "A synchronous read swallowed a change or duplicate refreshes raised events.");
            }
            finally
            {
                DisplayTopologyNative.Monitors = null;
            }
        });

        run("Background scene saves resolve display bindings only on the active lock view", () =>
        {
            using var fixture = new SceneTests.Fixture();
            var topology = new FakeDisplayTopologyService();
            using var bindings = new MonitorSceneBindingService(fixture.Settings, fixture.Service, topology);
            IAppHost.Host = new HostBuilder().ConfigureServices(services =>
            {
                services.AddSingleton<ISceneService>(fixture.Service);
                services.AddSingleton<IDisplayTopologyService>(topology);
                services.AddSingleton<IMonitorSceneBindingService>(bindings);
            }).Build();
            var window = Window.Current;
            var page = new OhMyLockScreen.MainPage();
            page.Load();
            window.Dispatcher.Drain();
            var scene = fixture.Service.Load(fixture.Service.ActiveSceneId);
            var baseline = topology.Reads;
            FlushFromOtherView("First save");
            Check(topology.Reads == baseline, "The save worker queried monitor bindings.");
            window.Dispatcher.Drain();
            Check(topology.Reads == baseline + 1 && page.RootScenePresenter.Scene?.Name == scene.Name,
                "The lock view did not reload the saved primary scene exactly once.");
            baseline = topology.Reads;
            FlushFromOtherView("Save before close");
            page.Unload();
            window.Dispatcher.Drain();
            Check(topology.Reads == baseline, "Queued work accessed monitor bindings after unloading.");

            void FlushFromOtherView(string name)
            {
                scene.Name = name;
                fixture.Service.QueueSave(scene);
                Window.Current = new Window();
                try
                {
                    fixture.Service.FlushPending();
                }
                finally
                {
                    Window.Current = window;
                }
            }
        });

        run("The lock view follows monitor hotplug, primary changes and unbinding without reloading unchanged scenes", () =>
        {
            using var fixture = new IslandFixture();
            var side = fixture.Scenes.Service.Create("Side");
            fixture.Bindings.SetMonitorScene(fixture.Secondary, side.SceneId);
            fixture.Topology.SetMonitors(fixture.Primary);
            IAppHost.Host = new HostBuilder().ConfigureServices(services =>
            {
                services.AddSingleton<ISceneService>(fixture.Scenes.Service);
                services.AddSingleton<IDisplayTopologyService>(fixture.Topology);
                services.AddSingleton<IMonitorSceneBindingService>(fixture.Bindings);
            }).Build();
            var window = Window.Current;
            var page = new OhMyLockScreen.MainPage();
            page.Load();
            window.Dispatcher.Drain();
            var primaryScene = page.RootScenePresenter.Scene;
            Check(PrivateXamlIslandHost.Created.Count == 0, "An unplugged monitor acquired a window.");

            Window.Current = new Window();
            fixture.Topology.SetMonitors(fixture.Primary, fixture.Secondary);
            Window.Current = window;
            Check(PrivateXamlIslandHost.Created.Count == 0, "A topology worker created a XAML island.");
            window.Dispatcher.Drain();
            Check(PrivateXamlIslandHost.Created is [{ View.Scene.SceneId: var scene }] && scene == side.SceneId,
                "Reconnecting a configured display did not restore its scene.");
            var host = PrivateXamlIslandHost.Created.Single();
            var previous = host.View.Scene;
            fixture.Topology.SetMonitors(fixture.Primary, fixture.Secondary with { DpiX = 144, DpiY = 144 });
            window.Dispatcher.Drain();
            Check(host.Monitor.DpiX == 144 && ReferenceEquals(host.View.Scene, previous)
                && ReferenceEquals(page.RootScenePresenter.Scene, primaryScene), "A DPI change restarted unrelated scenes.");

            fixture.Topology.SetMonitors(fixture.Primary with { IsPrimary = false }, fixture.Secondary with { IsPrimary = true });
            window.Dispatcher.Drain();
            Check(page.RootScenePresenter.Scene?.SceneId == side.SceneId && host.Disposed,
                "The primary view kept the old binding or left a duplicate secondary window.");
            fixture.Topology.SetMonitors(fixture.Primary, fixture.Secondary);
            window.Dispatcher.Drain();
            Check(page.RootScenePresenter.Scene?.SceneId == primaryScene!.SceneId && PrivateXamlIslandHost.Created.Count == 2,
                "Restoring primary and secondary assignments did not restore the original scenes.");
            fixture.Bindings.ClearMonitorScene(fixture.Secondary);
            window.Dispatcher.Drain();
            Check(PrivateXamlIslandHost.Created.All(item => item.Disposed), "Unbinding a monitor kept its scene on screen.");

            fixture.Bindings.SetMonitorScene(fixture.Secondary, side.SceneId);
            window.Close();
            window.Dispatcher.Drain();
            fixture.Topology.Refresh();
            Check(PrivateXamlIslandHost.Created.Count == 2 && window.Dispatcher.PendingCallbacks == 0,
                "A pending or new display notification recreated a window after close.");
            page.Unload();
        });

        run("Scene reloads cannot create secondary lock windows before the lock band is ready or during dismissal", () =>
        {
            using var fixture = new IslandFixture();
            SecondaryLockScreenNative.Band = 1;
            using var waiting = fixture.CreateManager();
            var startup = waiting.StartAsync();
            try
            {
                waiting.ReloadActiveScene();
                Check(PrivateXamlIslandHost.Created.Count == 0,
                    "A save created a secondary window before the primary entered the lock band.");
                waiting.BeginDismissalFromPrimary();
            }
            finally
            {
                waiting.Dispose();
                startup.WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
            }

            SecondaryLockScreenNative.Band = SecondaryLockScreenNative.ZBID_LOCK;
            using var ready = fixture.CreateManager();
            ready.StartAsync().GetAwaiter().GetResult();
            var host = PrivateXamlIslandHost.Created.Single();
            var original = host.View.Scene;
            Check(original != null && !host.DesktopStyle, "The ready lock view did not create the configured island.");
            host.DisplayChanged();
            ready.BeginDismissalFromPrimary();
            ready.ReloadActiveScene();
            ready.ReloadSceneIfBound(original!.SceneId);
            fixture.Topology.SetMonitors(fixture.Primary);
            Window.Current.Dispatcher.Drain();
            Check(host.View.Dismissed && !host.Disposed && ReferenceEquals(original, host.View.Scene),
                "Late saves or a queued display update interfered with dismissal.");
        });

        run("An unreadable replacement on a secondary monitor cannot leave the old scene visible", () =>
        {
            using var fixture = new IslandFixture();
            using var manager = fixture.CreateManager();
            manager.StartAsync().GetAwaiter().GetResult();
            var original = PrivateXamlIslandHost.Created.Single();
            var replacement = fixture.Scenes.Service.Create("Replacement");
            var id = replacement.SceneId;
            fixture.Bindings.SetMonitorScene(fixture.Secondary, id);
            var path = Path.Combine(fixture.Scenes.Service.GetSceneDirectory(id), "scene.json");
            var good = File.ReadAllBytes(path);
            File.WriteAllText(path, "invalid");
            File.WriteAllText(path + ".bak", "invalid backup");
            manager.ReloadActiveScene();
            Check(original.Disposed && original.View.Scene == null, "A previous monitor scene remained visible.");
            Check(PrivateXamlIslandHost.Created.All(host => host.Disposed), "An empty secondary window stayed open.");

            File.WriteAllBytes(path, good);
            manager.ReloadSceneIfBound(id);
            var recovered = PrivateXamlIslandHost.Created.Single(host => !host.Disposed);
            Check(recovered.View.Scene?.SceneId == id, "Saving the repaired scene did not restore its monitor.");
            var current = recovered.View.Scene;
            File.WriteAllText(path, "unreadable again");
            File.WriteAllText(path + ".bak", "invalid backup");
            manager.ReloadSceneIfBound(id);
            Check(!recovered.Disposed && ReferenceEquals(recovered.View.Scene, current),
                "A failed refresh of the same selection discarded its last good frame.");
        });

        run("ScenePreviewPage previews all bound monitors using lock-screen island lifecycle and respects host monitor bindings", () =>
        {
            var dataPath = ApplicationData.Current.LocalFolder.Path;
            var settingsPath = Path.Combine(dataPath, "Settings.json");
            using var settings = new SettingsService(NullLogger<SettingsService>.Instance, settingsPath);
            settings.ReloadSettings();
            using var scenes = new SceneService(settings, NullLogger<SceneService>.Instance, dataPath);
            scenes.Initialize();

            var scene1 = scenes.GetScenes()[0];
            var scene2 = scenes.Create("副屏预览场景");

            var primary = CreateMonitor(@"\\.\DISPLAY1", 1, "Main4K", true, 0, 0, 3840, 2160,
                @"\\?\DISPLAY#MAIN#UID1", 0x1111, 0x0001, "SN-1");
            var secondary = CreateMonitor(@"\\.\DISPLAY2", 2, "Side2K", false, 3840, 0, 2560, 1440,
                @"\\?\DISPLAY#SIDE#UID2", 0x2222, 0x0002, "SN-2");

            var topology = new FakeDisplayTopologyService(primary, secondary);
            using var bindingService = new MonitorSceneBindingService(settings, scenes, topology);

            using var host = new HostBuilder()
                .ConfigureServices(services =>
                {
                    services.AddSingleton<ISceneService>(scenes);
                    services.AddSingleton<IDisplayTopologyService>(topology);
                    services.AddSingleton<IMonitorSceneBindingService>(bindingService);
                })
                .Build();
            IAppHost.Host = host;

            PrivateXamlIslandHost.Created.Clear();
            SecondaryLockScreenNative.HostMonitor = primary.Handle;
            SecondaryLockScreenNative.Band = 1;
            try
            {
                // 1. Primary hosted, secondary unbound -> host loads primary scene, no secondary island spawned.
                var frame = new Frame();
                Window.Current.Content = frame;
                Check(frame.Navigate(typeof(ScenePreviewPage), null), "Failed to navigate to ScenePreviewPage.");
                var preview1 = (ScenePreviewPage)frame.Content!;
                preview1.Load();
                Check(preview1.RootScenePresenter.Scene?.SceneId == scene1.Id,
                    "Preview on primary monitor should load primary scene.");
                Check(PrivateXamlIslandHost.Created.Count == 0,
                    "No secondary island should be created when all other monitors are unbound.");
                preview1.Unload();

                // 2. Bind secondary to scene2, preview from primary -> spawns desktop-preview secondary island and syncs dismissal/disposal.
                bindingService.SetMonitorScene(secondary, scene2.SceneId);
                Check(frame.Navigate(typeof(ScenePreviewPage), null), "Failed to navigate to multi-monitor preview.");
                var preview2 = (ScenePreviewPage)frame.Content!;
                preview2.Load();
                Check(preview2.RootScenePresenter.Scene?.SceneId == scene1.Id,
                    "Primary preview window should display primary monitor's bound scene.");
                Check(PrivateXamlIslandHost.Created.Count == 1,
                    "Multi-monitor preview should create SecondaryLockScreenIslandManager for other bound monitors.");
                var island2 = PrivateXamlIslandHost.Created.Single();
                Check(island2.Monitor == secondary && island2.View.Scene?.SceneId == scene2.SceneId && island2.DesktopStyle,
                    "Desktop preview island manager should start immediately without ZBID_LOCK polling and use desktop preview window style.");
                preview2.RootScenePresenter.RequestDismissal();
                Check(island2.View.Dismissed,
                    "Dismissing preview should trigger synchronized dismissal on secondary preview islands.");
                preview2.Unload();
                Check(island2.Disposed, "Unloading ScenePreviewPage must dispose secondary preview islands.");

                // 3. Unbind secondary, move preview window to unbound secondary monitor -> host stays blank while primary gets island!
                bindingService.ClearMonitorScene(secondary);
                PrivateXamlIslandHost.Created.Clear();
                SecondaryLockScreenNative.HostMonitor = secondary.Handle;
                Check(frame.Navigate(typeof(ScenePreviewPage), null), "Failed to navigate to preview on secondary monitor.");
                var preview3 = (ScenePreviewPage)frame.Content!;
                preview3.Load();
                Check(preview3.RootScenePresenter.Scene == null && !preview3.RootScenePresenter.ShowSystemBackgroundPreview,
                    "Preview window hosted on an unbound secondary monitor must display no scene.");
                Check(PrivateXamlIslandHost.Created is [{ View.Scene.SceneId: var displayed }] && displayed == scene1.Id,
                    "When preview window is on secondary monitor, primary monitor's bound scene should be hosted via island.");
                preview3.Unload();

                // 4. Single-card preview (explicit scene Guid) -> loads target scene only, no multi-monitor islands.
                bindingService.SetMonitorScene(secondary, scene2.SceneId);
                PrivateXamlIslandHost.Created.Clear();
                SecondaryLockScreenNative.HostMonitor = primary.Handle;
                Check(frame.Navigate(typeof(ScenePreviewPage), scene2.SceneId), "Failed to navigate to single-card preview.");
                var preview4 = (ScenePreviewPage)frame.Content!;
                preview4.Load();
                Check(preview4.RootScenePresenter.Scene?.SceneId == scene2.SceneId,
                    "Single-card preview should display the requested scene.");
                Check(PrivateXamlIslandHost.Created.Count == 0,
                    "Single-card preview should not launch multi-monitor lockscreen islands.");
                preview4.Unload();
            }
            finally
            {
                SecondaryLockScreenNative.HostMonitor = 0;
                SecondaryLockScreenNative.Band = SecondaryLockScreenNative.ZBID_LOCK;
                PrivateXamlIslandHost.Created.Clear();
                Window.Current.Content = null;
                IAppHost.Host = null;
            }
        });
    }

    private sealed class IslandFixture : IDisposable
    {
        internal SceneTests.Fixture Scenes { get; } = new();
        internal DisplayMonitorInfo Primary { get; } = CreateMonitor("primary", 1, "Primary", true,
            0, 0, 1920, 1080, "primary-path", 1, 1, "primary");
        internal DisplayMonitorInfo Secondary { get; } = CreateMonitor("secondary", 2, "Secondary", false,
            1920, 0, 1920, 1080, "secondary-path", 2, 2, "secondary");
        internal FakeDisplayTopologyService Topology { get; }
        internal MonitorSceneBindingService Bindings { get; }

        internal IslandFixture()
        {
            PrivateXamlIslandHost.Created.Clear();
            Topology = new FakeDisplayTopologyService(Primary, Secondary);
            Bindings = new MonitorSceneBindingService(Scenes.Settings, Scenes.Service, Topology);
            Bindings.SetMonitorScene(Secondary, Scenes.Service.ActiveSceneId);
        }

        internal SecondaryLockScreenIslandManager CreateManager() =>
            new(Window.Current, Scenes.Service, Topology, Bindings, () => { });

        public void Dispose()
        {
            Bindings.Dispose();
            Scenes.Dispose();
            SecondaryLockScreenNative.Band = SecondaryLockScreenNative.ZBID_LOCK;
            PrivateXamlIslandHost.Created.Clear();
        }
    }

    private static DisplayMonitorInfo CreateMonitor(
        string deviceName,
        int index,
        string friendlyName,
        bool isPrimary,
        int left,
        int top,
        int width,
        int height,
        string devicePath,
        ushort manufacturer,
        ushort product,
        string? serial) =>
        new(
            Handle: index,
            DeviceName: deviceName,
            DisplayIndex: index,
            FriendlyName: friendlyName,
            IsPrimary: isPrimary,
            Left: left,
            Top: top,
            Right: left + width,
            Bottom: top + height,
            DpiX: 96,
            DpiY: 96,
            Identity: new MonitorIdentity
            {
                DevicePath = MonitorIdentity.NormalizeDevicePath(devicePath),
                EdidManufacturerId = manufacturer,
                EdidProductCodeId = product,
                EdidSerialNumber = MonitorIdentity.NormalizeSerial(serial),
                FriendlyName = friendlyName,
                FallbackDeviceName = deviceName,
                LastKnownWidth = width,
                LastKnownHeight = height
            });

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
