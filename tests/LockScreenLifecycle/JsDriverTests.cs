using System.ComponentModel;
using System.Diagnostics;
using System.Reactive.Disposables;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using OhMyLockScreen;
using OhMyLockScreen.Desktop;
using OhMyLockScreen.Core.Abstractions.Services.Audio;
using OhMyLockScreen.Core.Attributes.Serialization;
using OhMyLockScreen.Core.Models.Audio;
using OhMyLockScreen.Core.Helpers;
using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Models.Features.Appearance;
using OhMyLockScreen.Models.Scene;
using OhMyLockScreen.Services.Scripting;
using OhMyLockScreen.Services.Scripting.Drivers;
using OhMyLockScreen.Shared.Abstractions.Services.Scripting;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Abstractions.Services.Media;
using OhMyLockScreen.Shared.Abstractions.Services.SystemStatus;
using OhMyLockScreen.Shared.Extensions.Scripting;
using OhMyLockScreen.Shared.Models;
using OhMyLockScreen.Shared.Models.FeatureHost;
using OhMyLockScreen.Shared.Models.Media;
using OhMyLockScreen.Shared.Models.SystemStatus;
using OhMyLockScreen.Shared.Models.Scene;
using OhMyLockScreen.Shared.Models.Scripting;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media;

[JsDriverType]
internal partial record struct DriverSample(double Level, int Count);

internal class DriverReadingBase<T>
{
    public T Hour { get; set; } = default!;
    public int Minute = -1;
    public virtual int Offset { get; set; }
}

[JsDriverType]
internal sealed partial class DriverReading : DriverReadingBase<int>
{
    public override int Offset { get; set; }
    public int Second { get; init; }
}

[AutoJsonTypeName("test.driver.strict")]
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal partial class DriverModel : LayerSettings, IComponentSettings
{
    [ManagedProperty]
    [JsonPropertyName("customSample")]
    public partial DriverSample Sample
    {
        get; set;
    }
}

[AutoJsonTypeName("test.driver.extension")]
internal partial class ExtendedDriverSettings : ManagedObject, IComponentSettings
{
    [ManagedProperty]
    public partial double Speed { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement> Extra { get; set; } = [];
}

internal static partial class JsDriverTests
{
    private static readonly ManagedProperty<double> Spacing = LayerSettings.SpacingProperty;
    private const string PulseScript = "const pulse = usePulse();\nreturn () => pulse() * 0.3;";

    public static void Run(Action<string, Action> run)
    {
        run("Preview and screen saver hosts run JS drivers without loading editor services", DesktopHosts);
        run("JS driver configuration survives polymorphic scene copies and never saves its result", Serialization);
        run("JS driver metadata stays out of plugin extension data and strict model validation", PluginMetadata);
        run("JS drivers round-trip through settings interfaces and partial script patches", JsDriverSerializationTests.RoundTrip);
        run("JS drivers opt into base changes and use the existing temporary slot", TemporaryValues);
        run("JS hooks share one subscription and one sample per evaluation batch", Notifications);
        run("Time sources and animation functions sample one scene clock", TimeFunctions);
        run("Animation arguments are validated and editor declarations match built-ins", InvalidFunctions);
        run("Frame limits follow display cadence and live power and settings changes", FrameLimits);
        run("Driver notifications keep the latest sample, avoid empty frames and pause when hidden", FrameBatches);
        run("Driver edits and notifications during a frame wait for the next batch", NextFrame);
        run("JS drivers survive graph edits and release old scenes, properties and queued callbacks", Lifecycle);
        run("Volume, mute, battery, network, media, spectrum and clock reuse application services", BuiltIns);
        run("A reserved JS constructor name does not disable other drivers", InvalidConverterRegistration);
        run("JS constructors and generated plugin converters round-trip real typed values", Conversions);
        run("JS converters preserve inherited fields, properties and overrides in constructor order", InheritedMembers);
        run("JS drivers convert complex brushes, wallpaper options, nullable numbers, dates and enums", SpecialValues);
        run("Wallpaper Engine pushes effective edits and resets through pass-through drivers", WallpaperEdits);
        run("Invalid scripts fall back independently, enforce limits and recover on edit", Failures);
        run("JS diagnostics map syntax, initialization, runtime, library and limit failures back to the source", Diagnostics);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static JsDriverDefinition Script(string source) => new() { Script = source };

    private static void DesktopHosts()
    {
        foreach (var screenSaver in new[] { false, true })
        {
            using var desktop = new DesktopWindows(new Windows.System.DispatcherQueue());
            var services = new ServiceCollection();
            services.AddLogging();
            App.ConfigureServices(services, desktop, screenSaver);
            using var host = services.BuildServiceProvider();
            Check(host.GetService<IScriptService>() == null, "Editor scripting was enabled in a desktop rendering process.");
            var scene = new SceneSettings { Layers = [new LayerSettings()] };
            var layer = scene.Layers[0];
            layer.SetJsDriver(Spacing, Script("return () => clamp(42, 0, 20);"));
            using var attached = host.GetRequiredService<IJsDriverHost>().Attach(scene, new CoreDispatcher());
            Check(layer.Spacing == 20 && layer.BaseValues.Spacing == 8, layer.GetJsDriverError(Spacing) ?? "Host did not apply script.");
        }
    }

    private sealed class Pulse : IJsDriverSource<double>
    {
        private event Action? Changed;
        public int Subscribers
        {
            get; private set;
        }
        public int Reads
        {
            get; private set;
        }
        public double Value { get; private set; } = 0.5;

        public double GetValue()
        {
            Reads++;
            return Value;
        }

        public IDisposable Subscribe(Action invalidate)
        {
            Subscribers++;
            Changed += invalidate;
            return Disposable.Create(() =>
            {
                Subscribers--;
                Changed -= invalidate;
            });
        }

        public void Publish(double value)
        {
            Value = value;
            Changed?.Invoke();
        }
    }

    private sealed class Fixture : IDisposable
    {
        private readonly ServiceProvider _provider;
        public CoreDispatcher Dispatcher { get; } = new();
        public SceneSettings Scene { get; } = new() { Layers = [new LayerSettings { Spacing = 0.8 }] };
        public LayerSettings Layer => Scene.Layers[0];
        public Pulse Source { get; } = new();
        public JsDriverCatalog Catalog => _provider.GetRequiredService<JsDriverCatalog>();

        public Fixture(Action<IServiceCollection>? configure = null)
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddJsDrivers();
            services.AddJsDriverSource("usePulse", _ => Source);
            services.AddJsDriverConverter<DriverSample.JsConverter>();
            services.AddJsDriverTransform<DriverSample, DriverSample>("boost", v => new DriverSample(v.Level * 2, v.Count + 1));
            configure?.Invoke(services);
            _provider = services.BuildServiceProvider();
        }

        public IJsDriverAttachment Attach(bool visible = true, SceneSettings? scene = null) =>
            _provider.GetRequiredService<IJsDriverHost>().Attach(scene ?? Scene, Dispatcher, visible);

        public void RenderFrame()
        {
            Dispatcher.Drain();
            CompositionTarget.RenderFrame();
        }

        public void Dispose() => _provider.Dispose();
    }

    public static async Task PackageAsync()
    {
        using var scenes = new SceneTests.Fixture();
        var scene = scenes.Service.Create("驱动器场景");
        var layer = scene.Layers[0];
        layer.Spacing = 20;
        layer.SetJsDriver(Spacing, Script(PulseScript));
        layer.SetTemporaryValue(Spacing, 55);
        var settings = new OpacityFeatureSettings { Opacity = 0.5 };
        settings.SetJsDriver(OpacityFeatureSettings.OpacityProperty, new JsDriverDefinition { Enabled = false });
        layer.Features.Add(new FeatureInfo { Id = "omls.features.appearance.opacity", Settings = settings });
        scenes.Service.QueueSave(scene);
        scenes.Service.FlushPending();
        using var package = new MemoryStream();
        await scenes.Service.ExportAsync(scene.SceneId, package);
        package.Position = 0;
        var imported = await scenes.Service.ImportAsync(package);
        foreach (var copy in new[] { imported, scenes.Service.Duplicate(scene.SceneId) })
        {
            var copiedLayer = copy.Layers[0];
            Check(!copiedLayer.HasTemporaryValues && copiedLayer.Spacing == 20 &&
                  copiedLayer.GetJsDriver(Spacing) == Script(PulseScript) &&
                  copiedLayer.Features.Last().GetSettings<OpacityFeatureSettings>()
                      .GetJsDriver(OpacityFeatureSettings.OpacityProperty) is { Enabled: false },
                "Export or duplication lost script configuration, or retained a result.");
        }
    }

    private static void Serialization()
    {
        using var f = new Fixture();
        var opacity = new OpacityFeatureSettings { Opacity = 0.8 };
        var text = new TextComponentSettings();
        f.Layer.Features.Add(new FeatureInfo { Id = "omls.features.appearance.opacity", Settings = opacity });
        f.Layer.Children.Add(new ComponentSettings { Settings = text });
        var key = OpacityFeatureSettings.OpacityProperty;
        var textKey = TextComponentSettings.TextProperty;
        var saves = 0;
        using var graph = new ObservableSettingsGraph(f.Scene, (_, _, _) => saves++);
        using var session = f.Attach();
        opacity.SetJsDriver(key, Script(PulseScript));
        text.SetJsDriver(textKey, Script("return () => 'new text';") with
        {
            Enabled = false
        });
        f.Source.Publish(0.8);
        f.RenderFrame();
        Check(opacity.Opacity == 0.24 && saves == 2, $"Driver write saved or did not run: {opacity.GetJsDriverError(key)}, saves {saves}");
        var serialized = JsonSerializer.SerializeToElement(f.Layer, McpJsonOptionsFactory.GetOptions());
        var settings = serialized.GetProperty("Features")[0].GetProperty("Settings");
        var config = settings.GetProperty("$jsDrivers").GetProperty("Opacity");
        Check(config.GetProperty("enabled").GetBoolean() && config.GetProperty("script").GetString() == PulseScript &&
              settings.GetProperty("Opacity").GetDouble() == 0.8 && !serialized.TryGetProperty("$jsDrivers", out _),
            "JSON exposed the effective value or serialized an empty map.");

        var layer = ConfigureFileHelper.CopyObject(f.Scene).Layers.Single();
        var copy = layer.Features.Single().GetSettings<OpacityFeatureSettings>();
        Check(copy.GetJsDriver(key) == Script(PulseScript) && copy.Opacity == 0.8 && !copy.HasTemporaryValues &&
              layer.Children.Single().GetSettings<TextComponentSettings>().GetJsDriver(textKey) == text.GetJsDriver(textKey),
            "Scene clone lost a discriminator, copied temporary state or dropped a disabled script.");
        copy.SetJsDriver(key, null);
        Check(copy.JsDrivers == null && opacity.JsDrivers != null, "Changes leaked between copies.");
        var custom = new DriverModel();
        custom.SetJsDriver(DriverModel.SampleProperty, new JsDriverDefinition());
        Check(JsonSerializer.SerializeToElement(custom).GetProperty("$jsDrivers").TryGetProperty("customSample", out _),
            "JSON alias was lost.");
    }

    private static void PluginMetadata()
    {
        var settings = new ExtendedDriverSettings { Speed = 7 };
        settings.Extra["vendorField"] = JsonSerializer.SerializeToElement(42);
        settings.SetJsDriver(ExtendedDriverSettings.SpeedProperty, Script(PulseScript));
        var node = new ComponentSettings { Settings = settings };
        var copy = ConfigureFileHelper.CopyObject(node);
        var extra = copy.GetSettings<ExtendedDriverSettings>();
        Check(extra.Extra.Count == 1 && extra.Extra["vendorField"].GetInt32() == 42 &&
              extra.GetJsDriver(ExtendedDriverSettings.SpeedProperty) == Script(PulseScript),
            "$type or $jsDrivers leaked into the plugin's extension data.");
        var encoded = JsonSerializer.SerializeToElement(copy, McpJsonOptionsFactory.GetOptions());
        Check(encoded.GetProperty("Settings").EnumerateObject().Count(p => p.NameEquals("$type")) == 1,
            "A second round-trip emitted duplicate $type properties.");

        var strict = new DriverModel { Sample = new(0.35, 5) };
        strict.SetJsDriver(DriverModel.SampleProperty, new JsDriverDefinition());
        var strictCopy = ConfigureFileHelper.CopyObject(new ComponentSettings { Settings = strict }).GetSettings<DriverModel>();
        Check(strictCopy.Sample == strict.Sample && strictCopy.GetJsDriver(DriverModel.SampleProperty) != null,
            "Strict settings rejected the host's discriminator.");
    }

    private static void TemporaryValues()
    {
        using var f = new Fixture();
        var layer = f.Layer;
        layer.SetTemporaryValue(Spacing, 10);
        using var session = f.Attach();
        layer.SetJsDriver(Spacing, Script(PulseScript));
        Check(layer.Spacing == 0.15 && layer.BaseValues.Spacing == 0.8, layer.GetJsDriverError(Spacing) ?? "Wrong initial value.");
        layer.Spacing = 0.6;
        Check(layer.Spacing == 0.15 && f.Dispatcher.PendingCallbacks == 0, "An undeclared base value invalidated the closure.");
        var changes = new List<double>();
        layer.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(layer.Spacing))
            {
                changes.Add(layer.Spacing);
            }
        };
        layer.SetJsDriver(Spacing, Script("const p = usePulse(), v = useValue(); return () => p() * v();"));
        Check(layer.Spacing == 0.3 && changes.SequenceEqual([0.3]), "A script edit flashed the base or read the old override.");
        layer.Spacing = 0.2;
        f.RenderFrame();
        Check(layer.Spacing == 0.1, "Explicit dependency on a base edit did not update.");
        layer.SetJsDriver(Spacing, new JsDriverDefinition());
        layer.Spacing = 7;
        Check(layer.HasTemporaryValue(Spacing) && layer.Spacing == 7 && f.Source.Subscribers == 0, "Default passthrough failed.");
        layer.SetTemporaryValue(Spacing, 99);
        layer.SetJsDriver(Spacing, null);
        Check(layer.Spacing == 99, "Disabling removed a subsequent manual override.");
        layer.SetJsDriver(Spacing, Script(PulseScript));
        layer.SetJsDriver(Spacing, Script(PulseScript) with
        {
            Enabled = false
        });
        Check(!layer.HasTemporaryValues && layer.Spacing == 7 && layer.GetJsDriver(Spacing)?.Script == PulseScript,
            "Disabling failed to restore the latest base or lost the script.");
    }

    private static void Notifications()
    {
        using var f = new Fixture();
        var other = new LayerSettings();
        f.Scene.Layers.Add(other);
        f.Layer.SetJsDriver(Spacing, Script("""
            const a = usePulse(), b = usePulse();
            let count = 0;
            return () => {
                if (a() !== b() || a() !== a()) throw new Error('unstable');
                return ++count + a();
            };
            """));
        other.SetJsDriver(Spacing, f.Layer.GetJsDriver(Spacing));
        using var first = f.Attach();
        using var second = f.Attach();
        Check(f.Source.Subscribers == 1 && f.Source.Reads == 1 && f.Layer.Spacing == 1.5,
            f.Layer.GetJsDriverError(Spacing) ?? "Duplicate reads or closure initialization.");
        Task.Run(() => Parallel.For(0, 400, _ => f.Source.Publish(0.25))).Wait();
        Check(f.Dispatcher.PendingCallbacks == 1 && f.Layer.Spacing == 1.5, "Notifications escaped the view dispatcher.");
        f.RenderFrame();
        Check(f.Source.Reads == 2 && f.Layer.Spacing == 2.25 && other.Spacing == 2.25,
            "Burst did not coalesce or two instances shared closure state.");
        first.Dispose();
        Check(f.Source.Subscribers == 1, "One presenter disposed another presenter's subscriptions.");
        second.Dispose();
        Check(f.Source.Subscribers == 0 && !f.Layer.HasTemporaryValues && !other.HasTemporaryValues, "Leaked scene state.");
    }

    private static void Lifecycle()
    {
        using var f = new Fixture();
        using var session = f.Attach();
        var feature = new FeatureInfo();
        var model = new OpacityFeatureSettings();
        model.SetJsDriver(OpacityFeatureSettings.OpacityProperty, Script(PulseScript));
        feature.Settings = model;
        f.Layer.Features.Add(feature);
        Check(model.Opacity == 0.15, "Added child was ignored.");
        f.Source.Publish(1);
        feature.Settings = new OpacityFeatureSettings();
        f.RenderFrame();
        Check(!model.HasTemporaryValues && f.Source.Subscribers == 0, "Detached child was updated by a late event.");
        feature.Settings = model;
        f.Layer.Features.Clear();
        Check(!model.HasTemporaryValues && f.Source.Subscribers == 0, "Collection reset leaked subscriptions.");
    }

    private sealed class Status : ISystemStatusService
    {
        private readonly Dictionary<SystemStatusKind, SystemStatusSnapshot> _values = [];
        public int Acquisitions { get; private set; }
        public event EventHandler<SystemStatusChangedEventArgs>? Changed;
        public int Leases
        {
            get; private set;
        }
        public SystemStatusSnapshot GetState(SystemStatusKind kind) => _values.GetValueOrDefault(kind, SystemStatusSnapshot.Unavailable);

        public void Publish(SystemStatusKind kind, SystemStatusSnapshot value)
        {
            _values[kind] = value;
            Changed?.Invoke(this, new SystemStatusChangedEventArgs(kind));
        }

        public IDisposable Acquire(SystemStatusKind kind)
        {
            Acquisitions++;
            Leases++;
            return Disposable.Create(() => Leases--);
        }
    }

    private sealed class Media : IMediaStateService
    {
        public MediaState State { get; private set; } = MediaState.Empty;
        public MediaState Placeholder => MediaState.Empty;
        public event PropertyChangedEventHandler? PropertyChanged;
        public Task<bool> ExecuteAsync(MediaAction action, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> SeekAsync(TimeSpan position, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public void Publish(MediaState state)
        {
            State = state;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(State)));
        }
    }

    private sealed class DriverClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        private long _timestamp;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _timestamp;
        public override DateTimeOffset GetUtcNow() => Now;

        public void Advance(TimeSpan elapsed)
        {
            _timestamp += elapsed.Ticks;
            Now += elapsed;
        }
    }

    private sealed class Spectrum : IAudioSpectrumService
    {
        public AudioSpectrumSnapshot State { get; private set; } = AudioSpectrumSnapshot.Unavailable;
        public event EventHandler? Changed;
        public int Leases
        {
            get; private set;
        }

        public IDisposable Acquire()
        {
            Leases++;
            return Disposable.Create(() => Leases--);
        }

        public void Publish(DateTimeOffset timestamp)
        {
            State = new AudioSpectrumSnapshot
            {
                IsAvailable = true,
                Timestamp = timestamp,
                SampleRate = 48000,
                Power = Enumerable.Repeat(0.01f, 512).ToArray()
            };
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public void Disconnect()
        {
            State = AudioSpectrumSnapshot.Unavailable;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private static void BuiltIns()
    {
        var system = new Status();
        var media = new Media();
        var spectrum = new Spectrum();
        var clock = new DriverClock();
        using var f = new Fixture(services =>
        {
            services.AddSingleton<TimeProvider>(clock);
            services.AddSingleton<ISystemStatusService>(system);
            services.AddSingleton<IMediaStateService>(media);
            services.AddSingleton<IAudioSpectrumService>(spectrum);
        });
        using var session = f.Attach();
        Check(system.Leases == 0 && spectrum.Leases == 0, "Unused sources subscribed.");
        system.Publish(SystemStatusKind.Volume, new SystemStatusSnapshot { Percent = 50 });
        var layer = f.Layer;
        layer.SetJsDriver(Spacing, Script("const v = useVolume(); return () => v() * 0.3;"));
        system.Publish(SystemStatusKind.Volume, new SystemStatusSnapshot { Percent = 50, IsMuted = true });
        Check(f.Dispatcher.PendingCallbacks == 0 && layer.Spacing == 0.15, "Unrelated mute notification invalidated volume.");
        system.Publish(SystemStatusKind.Volume, new SystemStatusSnapshot { Percent = 50 });
        layer.SetJsDriver(Spacing, Script("const v = useVolume(), m = useMuted(); return () => m() ? 0 : v() * 0.3;"));
        Check(layer.Spacing == 0.15, layer.GetJsDriverError(Spacing) ?? "Volume not normalized.");
        system.Publish(SystemStatusKind.Volume, new SystemStatusSnapshot { Percent = 50, IsMuted = true });
        f.RenderFrame();
        Check(layer.Spacing == 0, "Mute notification missing.");

        layer.SetJsDriver(Spacing, Script("const b = useBattery(), c = useCharging(); return () => c() ? b() : 0;"));
        system.Publish(SystemStatusKind.Battery, new SystemStatusSnapshot { Percent = 70, IsCharging = true });
        f.RenderFrame();
        Check(layer.Spacing == 0.7, "Battery or charging notification missing.");
        var name = LayerSettings.NameProperty;
        layer.SetJsDriver(name, Script("""
            const n = useNetwork(), again = useNetwork(), m = useMedia();
            return () => n() === again() ? n().kind + ' ' + n().name + ' ' + m().title : 'unstable';
            """));
        system.Publish(SystemStatusKind.Network, new SystemStatusSnapshot { NetworkKind = SystemNetworkKind.WiFi, NetworkName = "Office" });
        media.Publish(new MediaState { HasSession = true, Title = "Song" });
        f.RenderFrame();
        Check(layer.Name == "WiFi Office Song", layer.GetJsDriverError(name) ?? layer.Name);
        layer.SetJsDriver(Spacing, Script("const s = useSpectrum(); return () => s().length === 64 ? s()[0] : -1;"));
        Check(layer.Spacing == 0 && spectrum.Leases == 1, "No initial silence.");
        clock.Now += TimeSpan.FromMilliseconds(33);
        spectrum.Publish(clock.Now);
        f.RenderFrame();
        Check(layer.Spacing > 0, layer.GetJsDriverError(Spacing) ?? "No spectrum.");
        clock.Now += TimeSpan.FromMilliseconds(33);
        spectrum.Disconnect();
        f.RenderFrame();
        Check(layer.Spacing == 0 && spectrum.Leases == 1, "A single disconnect notification left residual spectrum levels.");
        clock.Now += TimeSpan.FromMilliseconds(33);
        spectrum.Publish(clock.Now);
        f.RenderFrame();
        Check(layer.Spacing > 0, "Spectrum did not resume after reconnecting.");
        layer.SetJsDriver(Spacing, Script("const t = useTime(); return () => new Date(t()).getTime();"));
        Check(layer.Spacing == clock.Now.ToUnixTimeMilliseconds() && spectrum.Leases == 0,
            "Clock or spectrum disposal failed.");
        session.Dispose();
        Check(system.Leases == 0, "System observers leaked.");
    }

    private sealed class InvalidConverter : JsDriverConverter<Guid>
    {
        public override string Name => "default";
        public override IReadOnlyList<JsDriverParameter> Members => [];
        public override void Write(IJsDriverObjectWriter writer, Guid value) => throw new NotSupportedException();
        public override Guid Read(IJsDriverObjectReader reader) => throw new NotSupportedException();
    }

    private static void InvalidConverterRegistration()
    {
        using var f = new Fixture(services => services.AddJsDriverConverter<InvalidConverter>());
        using var session = f.Attach();
        f.Layer.SetJsDriver(Spacing, Script("return () => clamp(boost(DriverSample(2, 3)).level, 0, 3);"));
        Check(f.Layer.Spacing == 3, f.Layer.GetJsDriverError(Spacing) ?? "A bad plugin blocked a valid driver.");
        Check(!f.Catalog.Converters.ContainsKey(typeof(Guid)) && !f.Catalog.GetDeclarations(Spacing).Contains("interface default"),
            "The invalid constructor was published to scripts or editor declarations.");
    }

    private static void InheritedMembers()
    {
        using var f = new Fixture(services =>
        {
            services.AddJsDriverConverter<DriverReading.JsConverter>();
            services.AddJsDriverTransform<DriverReading, DriverReading>("roundTrip", reading => reading);
        });
        using var session = f.Attach();
        var name = LayerSettings.NameProperty;
        f.Layer.SetJsDriver(name, Script("""
            const time = roundTrip(new DriverReading(7, 34, 8, 59));
            return () => [time.hour, time.minute, time.offset, time.second].join('/');
            """));
        Check(f.Layer.Name == "7/34/8/59", f.Layer.GetJsDriverError(name) ?? "Inherited JS value was lost.");
        Check(f.Catalog.GetDeclarations(name).Contains(
            "new (hour: number, minute: number, offset: number, second: number): DriverReading"),
            "Constructor declarations lost inherited members or duplicated an override.");
    }

    private static void Conversions()
    {
        using var f = new Fixture();
        var border = new BorderFeatureSettings();
        f.Layer.Features.Add(new FeatureInfo { Settings = border });
        using var session = f.Attach();
        border.SetJsDriver(BorderFeatureSettings.BorderBrushProperty, Script("""
            return () => new SolidColorBrush(mixColor(hexColor("#000000"), new Color(255, 0, 0), 0.5));
            """));
        Check(border.BorderBrush is SolidColorBrush { Color: { R: 128, G: 0, B: 0, A: 255 } },
            border.GetJsDriverError(BorderFeatureSettings.BorderBrushProperty) ?? "Invalid brush.");
        border.SetJsDriver(BorderFeatureSettings.PaddingProperty, Script("""
            const size = new Size(2, 3), v = Vector2(4, 5);
            return () => Thickness(size.width, size.height, v.x, v.y);
            """));
        Check(border.Padding == new Thickness(2, 3, 4, 5), border.GetJsDriverError(BorderFeatureSettings.PaddingProperty) ?? "Thickness mismatch.");
        border.SetJsDriver(BorderFeatureSettings.BorderBrushProperty, Script("return () => null;"));
        Check(border.BorderBrush == null && border.HasTemporaryValue(BorderFeatureSettings.BorderBrushProperty), "Null result was treated as clear.");
        f.Layer.SetJsDriver(Spacing, Script("""
            const sample = boost(new DriverSample(0.2, 1));
            return () => lerp(map(sample.level, 0, 1, 0, 10), sample.count, easeInOut(0.5));
            """));
        Check(f.Layer.Spacing == 3, f.Layer.GetJsDriverError(Spacing) ?? "Typed plugin transform failed.");
        var declarations = f.Catalog.GetDeclarations(Spacing);
        Check(declarations.Contains("useValue(): () => number") && declarations.Contains("usePulse(): () => number")
            && declarations.Contains("boost(value: DriverSample): DriverSample") && declarations.Contains("level: number"),
            "Plugin type declarations missing.");
        var custom = new DriverModel { Sample = new DriverSample(0.3, 10) };
        custom.SetJsDriver(DriverModel.SampleProperty, Script("const v = useValue(); return () => boost(v());"));
        f.Scene.Layers.Add(custom);
        Check(custom.Sample == new DriverSample(0.6, 11) && custom.BaseValues.Sample == new DriverSample(0.3, 10),
            custom.GetJsDriverError(DriverModel.SampleProperty) ?? "Generated property conversion failed.");
    }

    private static void SpecialValues()
    {
        using var f = new Fixture();
        var gradient = new LinearGradientBrush { Opacity = 0.6 };
        var border = new BorderFeatureSettings { BorderBrush = gradient };
        f.Layer.Features.Add(new FeatureInfo { Settings = border });
        var clock = new CountdownComponentSettings { CountdownFontSize = null };
        var web = new WebView2ComponentSettings { WallpaperEngineProperties = new() { ["factor"] = JsonSerializer.SerializeToElement(2) } };
        f.Layer.Children.Add(new ComponentSettings { Settings = clock });
        f.Layer.Children.Add(new ComponentSettings { Settings = web });
        using var session = f.Attach();
        border.SetJsDriver(BorderFeatureSettings.BorderBrushProperty, Script("""
            const v = useValue();
            return () => ({ ...v(), Opacity: 0.25 });
            """));
        Check(border.BorderBrush is LinearGradientBrush { Opacity: 0.25 } && gradient.Opacity == 0.6,
            border.GetJsDriverError(BorderFeatureSettings.BorderBrushProperty) ?? "Gradient mutated its base.");
        web.SetJsDriver(WebView2ComponentSettings.WallpaperEnginePropertiesProperty, Script("""
            const options = useValue();
            return () => ({ ...options(), factor: options().factor + 1 });
            """));
        Check(web.WallpaperEngineProperties!["factor"].GetInt32() == 3 &&
              web.BaseValues.WallpaperEngineProperties!["factor"].GetInt32() == 2,
            web.GetJsDriverError(WebView2ComponentSettings.WallpaperEnginePropertiesProperty) ?? "Wallpaper dictionary mismatch.");
        clock.SetJsDriver(CountdownComponentSettings.CountdownFontSizeProperty, Script("const v = useValue(); return () => v() ?? 17;"));
        clock.SetJsDriver(CountdownComponentSettings.StartTimeProperty, Script("return () => new Date(2026, 5, 1);"));
        clock.SetJsDriver(CountdownComponentSettings.WeekStartProperty, Script("return () => 'Wednesday';"));
        clock.SetJsDriver(CountdownComponentSettings.CycleDurationProperty, Script("return () => 65000;"));
        Check(clock.CountdownFontSize == 17 && clock.StartTime == new DateTime(2026, 6, 1) &&
              clock.WeekStart == DayOfWeek.Wednesday && clock.CycleDuration == TimeSpan.FromSeconds(65),
            "Nullable property, date, duration or enum conversion failed.");
    }

    private static void WallpaperEdits()
    {
        using var f = new Fixture();
        var web = new WebView2ComponentSettings();
        f.Layer.Children.Add(new ComponentSettings { Settings = web });
        using var session = f.Attach();
        var properties = WebView2ComponentSettings.WallpaperEnginePropertiesProperty;
        web.SetJsDriver(properties, new JsDriverDefinition());
        web.SetJsDriver(WebView2ComponentSettings.WallpaperEngineFilePropertiesProperty, new JsDriverDefinition());
        var updates = new List<(string? Key, bool Reset)>();
        web.WallpaperEnginePropertyUpdated += (_, args) => updates.Add((args.PropertyKey, args.IsReset));
        web.SetWallpaperEngineProperty("speed", JsonSerializer.SerializeToElement(7));
        web.SetWallpaperEngineFileProperty("image", new string('b', 64), "photo.png");
        Check(updates is [("speed", false), ("image", false)] && web.WallpaperEngineProperties!["speed"].GetInt32() == 7
              && web.WallpaperEngineFileProperties!["image"].FileName == "photo.png",
            "Pass-through edits did not push one update per key.");

        updates.Clear();
        web.ClearWallpaperEngineProperties();
        web.ClearWallpaperEngineProperties();
        Check(updates is [(null, true)] && web.WallpaperEngineProperties == null && web.WallpaperEngineFileProperties == null,
            "Clearing both pass-through dictionaries must push a single reset.");

        updates.Clear();
        web.SetJsDriver(properties, Script("return () => ({ speed: 5 });"));
        web.SetWallpaperEngineProperty("speed", JsonSerializer.SerializeToElement(2));
        web.ClearWallpaperEngineProperties();
        Check(updates.Count == 0 && web.WallpaperEngineProperties!["speed"].GetInt32() == 5,
            "Edits hidden by an override should not be pushed.");
    }

    private static void Diagnostics()
    {
        using var f = new Fixture();
        using var session = f.Attach();
        var changes = 0;
        f.Layer.JsDriverErrorChanged += _ => changes++;
        Verify("\r\n  const a = ;", JsDriverErrorKind.Syntax, 2, 13);
        Verify("\n  throw Error('bad');", JsDriverErrorKind.Initialization, 2, 9);
        Verify("return () => {\n  return missing;\n}", JsDriverErrorKind.Runtime, 2, 10);
        Verify("return () => {\n  return 'text';\n}", JsDriverErrorKind.Runtime, 2, 10);
        Verify("return () => {\n  return map(1, 0, 0, 1, 2);\n}", JsDriverErrorKind.Runtime, 2, 10);
        Verify("return () => {\n  while (true) {}\n}", JsDriverErrorKind.Limit, 2, 16);
        Verify("\nreturn () => {\n  while (true) {}\n}", JsDriverErrorKind.Limit, 3, 16);
        Check(changes == 7, "A diagnostic at a new position must notify even if its message is unchanged.");
        f.Layer.SetJsDriver(Spacing, null);
        Check(changes == 8 && f.Layer.GetJsDriverDiagnostic(Spacing) == null, "Removed driver retained its error.");

        void Verify(string script, JsDriverErrorKind kind, int line, int column)
        {
            f.Layer.SetJsDriver(Spacing, Script(script));
            var result = f.Layer.GetJsDriverDiagnostic(Spacing);
            Check(result != null && result.Kind == kind && result.Line == line && result.Column == column,
                $"Expected {kind} at {line}:{column}, got {result}");
        }
    }

    private static void Failures()
    {
        using var f = new Fixture();
        var layer = f.Layer;
        using var session = f.Attach();
        layer.SetJsDriver(LayerSettings.NameProperty, Script("return () => 'still running';"));
        foreach (var invalid in new[]
        {
            "invalid ?!", "return 2;", "return () => 'text';", "return () => NaN;", "return () => usePulse()();",
            "return () => omls;", "return () => System.Environment;", "return () => eval('42');",
            "const p = usePulse(); throw Error('failed');", "return () => { while (true) {} };"
        })
        {
            layer.SetJsDriver(Spacing, Script(invalid));
            Check(layer.Spacing == 0.8 && !layer.HasTemporaryValue(Spacing) && layer.GetJsDriverError(Spacing) != null &&
                  layer.Name == "still running" && f.Source.Subscribers == 0, $"Failed to isolate {invalid}");
        }
        layer.SetJsDriver(Spacing, Script(PulseScript));
        Check(layer.GetJsDriverError(Spacing) == null && layer.Spacing == 0.15, "Script edit did not recover.");
    }

    public static void Measure()
    {
        using var f = new Fixture();
        for (var i = 1; i < 100; i++)
        {
            f.Scene.Layers.Add(new LayerSettings());
        }

        foreach (var layer in f.Scene.Layers)
        {
            layer.SetJsDriver(Spacing, Script(PulseScript));
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        var startAttach = Stopwatch.GetTimestamp();
        using var session = f.Attach();
        var setup = Stopwatch.GetElapsedTime(startAttach);
        var setupBytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"100 scripts initialized in {setup.TotalMilliseconds:F2}ms, allocated {setupBytes / 1024d:F1} KiB");
        for (var i = 0; i < 100; i++)
        {
            Frame(i);
        }

        var reads = f.Source.Reads;
        var times = new double[1000];
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < times.Length; i++)
        {
            var start = Stopwatch.GetTimestamp();
            Frame(i);
            times[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
        var bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
        Array.Sort(times);
        Check(f.Source.Reads - reads == times.Length && f.Scene.Layers.All(l => l.Spacing == 0.3 && l.GetJsDriverError(Spacing) == null),
            "Benchmark skipped updates.");
        Console.WriteLine($"100 scripts x 1000 batches: median={times[500]:F3}ms p95={times[950]:F3}ms " +
                          $"max={times[^1]:F3}ms, {bytes / 100000d:F1} B/eval on dispatch thread, reads={f.Source.Reads - reads}");

        void Frame(int i)
        {
            f.Source.Publish(i % 2);
            f.RenderFrame();
        }
    }
}
