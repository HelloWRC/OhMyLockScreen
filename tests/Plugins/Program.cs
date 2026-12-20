using System.IO.Compression;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OhMyLockScreen.Core.Plugins;

await MarketTests.RunAsync();

using var fixture = new PluginFixture();
var logger = new TestLogger();
var catalog = new PluginCatalog(fixture.Root, logger);
catalog.PrepareStartup();
Check(catalog.Plugins.Count == 0 && catalog.ReadActive().Count == 0, "Expected an empty catalog");

await Install("example.a", "example.b");
await Install("example.b");
Check(catalog.Plugins.Count == 0 && catalog.GetPendingInstalls().Count == 2, "Install was not deferred");
catalog.PrepareStartup();
Check(catalog.ReadActive().Count == 2, "Installed plugins missing");
var services = new ServiceCollection();
var context = new HostBuilderContext(new Dictionary<object, object>());
PluginLoader.Initialize(context, services, catalog.Plugins, catalog.ConfigsPath, false, logger: logger);
Check(catalog.Plugins.All(p => p.IsLoaded), string.Join("; ", catalog.Plugins.Select(p => p.Error)));
Check(services.Select(s => s.ImplementationInstance).SequenceEqual(["example.b", "example.a"]), "Dependency order");
Check(catalog.Plugins.All(p => p.Instance!.GetType().Assembly != typeof(ExamplePlugin).Assembly), "Loaded via default context");
Check(catalog.Plugins[0].Instance!.GetType() != catalog.Plugins[1].Instance!.GetType(), "Shared private assemblies");
Check(!context.Properties.ContainsKey(typeof(PluginInfo)), "Leaked plugin context");
Check(logger.Contains(LogLevel.Information, "已暂存插件 example.a") &&
      logger.Contains(LogLevel.Information, "插件 example.a 安装完成") &&
      logger.Contains(LogLevel.Information, "example.b → example.a"), "Missing install or load order diagnostics");
Console.WriteLine("PASS: pending installs, dependency resolution and per-plugin ALC");

var incompatible = catalog.ReadActive();
incompatible.Single(p => p.Manifest.Id == "example.a").Manifest.Dependencies.Single().Version = "2.0";
PluginLoader.Initialize(context, new ServiceCollection(), incompatible, catalog.ConfigsPath, false, logger: logger);
Check(logger.Contains(LogLevel.Error, "依赖版本不兼容，依赖 example.b"), "Missing dependency version diagnostics");

using var exported = new MemoryStream();
await catalog.ExportAsync("example.a", exported);
exported.Position = 0;
Check(PluginCatalog.InspectPackage(exported).Id == "example.a", "Export failed");
catalog.SetEnabled("example.b", false);
catalog.SetUninstall("example.a", true);
Check(catalog.ReadActive().Count == 2, "Pending changes leaked to reconnect");
catalog.SetUninstall("example.a", false);
catalog.PrepareStartup();
Check(catalog.ReadActive().Single().Manifest.Id == "example.a", "Disable or undo uninstall failed");
PluginLoader.Initialize(context, new ServiceCollection(), catalog.Plugins, catalog.ConfigsPath, false, logger: logger);
Check(catalog.Plugins.Single(p => p.Manifest.Id == "example.a").Error != null, "Missing required dependency");
Check(logger.Contains(LogLevel.Information, "插件 example.b 启用状态") &&
      logger.Contains(LogLevel.Information, "插件 example.a 待卸载状态") &&
      logger.Contains(LogLevel.Error, "缺少依赖，依赖 example.b"), "Missing state or dependency diagnostics");
Console.WriteLine("PASS: export, reconnect, disable, undo uninstall, missing dependency");

await Install("cycle.one", "cycle.two");
await Install("cycle.two", "cycle.one");
await Install("example.broken");
catalog.PrepareStartup();
var failed = new ServiceCollection();
PluginLoader.Initialize(context, failed, catalog.Plugins, catalog.ConfigsPath, false, logger: logger);
Check(!catalog.Plugins.Any(p => p.IsLoaded) && failed.Count == 0, "Failed initialization leaked services");
Check(catalog.Plugins.Where(p => p.Manifest.Id.StartsWith("cycle.")).All(p => p.Error != null), "Cycle was missed");
Check(logger.Contains(LogLevel.Error, "循环依赖") &&
      logger.Contains(LogLevel.Error, "example.broken 加载失败，阶段 注册服务") &&
      !logger.Text.Contains("Expected failure"), "Missing failure stage or exposed plugin exception message");
Console.WriteLine("PASS: cyclic dependencies and registration rollback");

foreach (var validId in new[] { "a", "aB", "dev.Example.MyClock", "example.Clock-UI2", "a" + new string('Z', 127) })
{
    Check(PluginManifest.IsValidId(validId), $"Valid ID rejected: {validId}");
}
foreach (var badId in new[] { "../outside", "c:omls", "nul.dll", "cOn.Test", "lPt1", "dev..test",
             "Dev.Test", "A", "1Clock", "dev._Clock", "a" + new string('Z', 128) })
{
    Check(!PluginManifest.IsValidId(badId), $"Invalid ID accepted: {badId}");
}
foreach (var badPath in new[] { "../escape", @"..\escape", @"C:\escape", "/escape", "file:stream", "CON", "plugin.dll" })
{
    using var invalid = Package("example.bad", "", badPath);
    try
    {
        await catalog.StageInstallAsync(invalid);
        throw new Exception("Accepted invalid entry " + badPath);
    }
    catch (InvalidDataException) { }
}
Check(!File.Exists(Path.Combine(fixture.Root, "escape")), "Path traversal");
Console.WriteLine("PASS: invalid package IDs, paths, streams and duplicates");

await Install("example.remove");
catalog.PrepareStartup();
var installed = catalog.Plugins.Single(p => p.Manifest.Id == "example.remove");
Directory.Move(installed.DirectoryPath, Path.Combine(fixture.Root, "PluginState", "example.remove.old"));
catalog.PrepareStartup();
Check(logger.Contains(LogLevel.Warning, "已恢复插件 example.remove") && Directory.Exists(installed.DirectoryPath),
    "Interrupted update recovery was not recorded");
File.WriteAllText(Path.Combine(catalog.PackagesPath, "example.remove" + PluginCatalog.PackageExtension), "damaged");
catalog.PrepareStartup();
Check(catalog.Errors.Count != 0 && Directory.Exists(installed.DirectoryPath), "Failed update removed original");
catalog.SetUninstall("example.remove", true);
catalog.PrepareStartup();
Check(!Directory.Exists(installed.DirectoryPath), "Uninstall did not commit");
Check(logger.Contains(LogLevel.Warning, "插件 example.remove 更新失败") &&
      logger.Contains(LogLevel.Information, "已卸载插件 example.remove") &&
      !logger.Text.Contains(fixture.Root), "Missing update or removal diagnostics, or exposed local paths");
Console.WriteLine("PASS: update failure preserves installation and removal commits on restart");

async Task Install(string id, string dependency = "")
{
    using var stream = Package(id, dependency);
    await catalog.StageInstallAsync(stream);
}

static MemoryStream Package(string id, string dependency, string? extra = null)
{
    var stream = new MemoryStream();
    using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, true))
    {
        using (var manifest = new StreamWriter(archive.CreateEntry("manifest.yml").Open()))
        {
            manifest.WriteLine($"id: {id}");
            manifest.WriteLine($"name: {id}");
            manifest.WriteLine("version: 1.0.0.0");
            manifest.WriteLine("apiVersion: 1.0.0.0");
            manifest.WriteLine("entranceAssembly: Plugin.dll");
            if (dependency.Length > 0)
            {
                manifest.WriteLine($"dependencies:\n  - id: {dependency}");
            }
        }
        archive.CreateEntryFromFile(Assembly.GetExecutingAssembly().Location, "Plugin.dll");
        if (extra != null) archive.CreateEntry(extra);
    }
    stream.Position = 0;
    return stream;
}

static void Check(bool result, string message)
{
    if (!result) throw new InvalidOperationException(message);
}

public sealed class ExamplePlugin : PluginBase
{
    public override void Initialize(HostBuilderContext context, IServiceCollection services)
    {
        if (context.GetPluginInfo() != Info) throw new InvalidOperationException("Wrong plugin context");
        services.AddSingleton(Info.Manifest.Id);
        if (Info.Manifest.Id == "example.broken") throw new Exception("Expected failure");
    }
}

internal sealed class PluginFixture : IDisposable
{
    public string Root { get; } = Directory.CreateTempSubdirectory("omls-plugin-tests-").FullName;
    public void Dispose() => Directory.Delete(Root, true);
}
