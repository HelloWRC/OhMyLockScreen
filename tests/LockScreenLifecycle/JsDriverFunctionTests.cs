using Microsoft.Extensions.DependencyInjection;
using OhMyLockScreen.Shared.Extensions.Scripting;
using OhMyLockScreen.Shared.Models.Scene;

internal static partial class JsDriverTests
{
    private static void TimeFunctions()
    {
        var clock = new DriverClock { Now = DateTimeOffset.FromUnixTimeMilliseconds(1_700_000_000_123) };
        using var f = new Fixture(services => services.AddSingleton<TimeProvider>(clock));
        f.Layer.SetJsDriver(Spacing, Script("return useFrameTime();"));

        LayerSettings Add(string script)
        {
            var layer = new LayerSettings();
            layer.SetJsDriver(Spacing, Script(script));
            f.Scene.Layers.Add(layer);
            return layer;
        }

        var diagonal = Math.Sqrt(0.5);
        (LayerSettings Layer, double[] Expected)[] cases =
        [
            (Add("return useSceneTime();"), [0, 250, 500, 750, 1000]),
            (Add("return useSin(1000);"), [0, 1, 0, -1, 0]),
            (Add("return useCos(1000);"), [1, 0, -1, 0, 1]),
            (Add("return useSin(2000);"), [0, diagonal, 1, diagonal, 0]),
            (Add("return useCos(2000);"), [1, diagonal, 0, -diagonal, -1]),
            (Add("return useTriangle(1000);"), [-1, 0, 1, 0, -1]),
            (Add("return useSawtooth(1000);"), [-1, -0.5, 0, 0.5, -1]),
            (Add("return useSquare(1000);"), [1, 1, -1, -1, 1]),
            (Add("return useLinear(-4, 2);"), [2, 1, 0, -1, -2]),
            (Add("return useSin(1000, { min: 0.2, max: 1, phase: 0.25 });"), [1, 0.6, 0.2, 0.6, 1]),
            (Add("return useTriangle(1000, { phase: -0.25 });"), [0, -1, 0, 1, 0]),
            (Add("return useSquare(1000, { min: 0, phase: 1.5 });"), [0, 0, 1, 1, 0]),
            (Add("""
                const fast = useCos(500);
                const slow = useCos(1000);
                return () => fast() - slow();
                """), [0, -1, 2, -1, 0])
        ];

        using var session = f.Attach();
        for (var quarter = 0; quarter <= 4; quarter++)
        {
            if (quarter == 2)
            {
                clock.Now -= TimeSpan.FromHours(1);
            }
            if (quarter > 0)
            {
                clock.Advance(TimeSpan.FromMilliseconds(250));
                f.RenderFrame();
            }

            Check(f.Layer.Spacing == clock.Now.ToUnixTimeMilliseconds(),
                f.Layer.GetJsDriverError(Spacing) ?? "Frame time did not track the Unix clock.");
            foreach (var (layer, expected) in cases)
            {
                Check(layer.GetJsDriverError(Spacing) == null && Math.Abs(layer.Spacing - expected[quarter]) < 1e-9,
                    layer.GetJsDriverError(Spacing) ??
                    $"{layer.GetJsDriver(Spacing)?.Script} at {quarter * 250} ms: expected {expected[quarter]}, got {layer.Spacing}.");
            }
        }

        f.Layer.SetJsDriver(Spacing, Script("return useLinear(90);"));
        Check(f.Layer.Spacing == 90, "Editing a driver reset the scene clock.");
        clock.Advance(TimeSpan.FromSeconds(4));
        f.RenderFrame();
        Check(f.Layer.Spacing == 450 && f.Layer.BaseValues.Spacing == 0.8,
            "The linear driver wrapped, advanced by frame count, or changed the base value.");
    }

    private static void InvalidFunctions()
    {
        string[] waves = ["useSin", "useCos", "useTriangle", "useSawtooth", "useSquare"];
        string[] reserved = [.. waves, "useLinear", "useFrameTime", "useSceneTime"];
        using var f = new Fixture(services =>
        {
            services.AddSingleton<TimeProvider>(new DriverClock());
            foreach (var name in reserved)
            {
                services.AddJsDriverSource(name, _ => new Pulse());
            }
        });
        var declarations = f.Catalog.GetDeclarations(Spacing);
        Check(!f.Catalog.Sources.Any(source => reserved.Contains(source.Name)),
            "A plugin shadowed a built-in animation driver.");
        Check(declarations.Contains("useFrameTime(): () => number") &&
              declarations.Contains("useSceneTime(): () => number") &&
              declarations.Contains("useLinear(speed: number, initial?: number): () => number") &&
              waves.All(name => declarations.Contains($"{name}(periodMs: number, options?:")) &&
              declarations.Contains("min?: number") && declarations.Contains("max?: number") &&
              declarations.Contains("phase?: number"), "Incomplete animation declarations.");

        using var session = f.Attach();
        string[] invalid =
        [
            "useSin(0)", "useCos(-1)", "useTriangle(Infinity)", "useSawtooth(NaN)", "useSquare('1000')",
            "useCos(1000, null)", "useSin(1000, [])", "useSquare(1000, { phase: NaN })",
            "useTriangle(1000, { min: 2, max: 1 })", "useSawtooth(1000, { max: Infinity })",
            "useLinear()", "useLinear('5')", "useLinear(3, -Infinity)",
            "() => useSceneTime()()", "() => useFrameTime()()", "() => useSin(1000)()"
        ];
        foreach (var expression in invalid)
        {
            f.Layer.SetJsDriver(Spacing, Script($"return {expression};"));
            Check(f.Layer.GetJsDriverError(Spacing) != null && !f.Layer.HasTemporaryValue(Spacing) && f.Layer.Spacing == 0.8,
                $"Invalid animation was accepted: {expression}.");
        }

        f.Layer.SetJsDriver(Spacing, Script("return useCos(1000, { max: 2 });"));
        Check(f.Layer.Spacing == 2 && f.Layer.GetJsDriverError(Spacing) == null,
            "A valid animation did not recover after a parameter error.");
    }
}
