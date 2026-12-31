using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using OhMyLockScreen.Core.Plugins;
using OhMyLockScreen.Core.Plugins.Market;

internal static class MarketTests
{
    public static async Task RunAsync()
    {
        var directory = Directory.CreateTempSubdirectory("omls-market-");
        try
        {
            using var handler = new IndexServer();
            using var http = new HttpClient(handler);
            var logger = new TestLogger();
            var client = new PluginMarketClient(http, Path.Combine(directory.FullName, "cache"), logger);
            var empty = await client.LoadAsync([new PluginSource("")], true);
            Check(handler.Requests.Count == 0 && empty.Plugins.Count == 0 && empty.Errors.Count == 0,
                "An empty source attempted to contact a server.");

            var root = Manifest("example.Clock", "2.0", "eXample.Shared-API");
            root.Readme = "{root}/README.md";
            var dependency = Manifest("eXample.Shared-API", "1.0");
            var clock = Package(root);
            var shared = Package(dependency);
            var source = new PluginSource("https://first.invalid/index.zip?token=source-secret&time={time}", "alternate");
            var secondary = new PluginSource("https://second.invalid/index.zip");

            handler.Content["https://first.invalid/index.zip"] = Index(new
            {
                DownloadMirrors = new Dictionary<string, string>
                {
                    ["main"] = "https://main.invalid",
                    ["alternate"] = "https://mirror.invalid"
                },
                Plugins = new[]
                {
                    new
                    {
                        Manifest = root,
                        DownloadUrl = "{root}/clock.omls-plugin?token=download-secret",
                        DownloadSha256 = Convert.ToHexString(SHA256.HashData(clock)),
                        RealIconPath = "{root}/icon.png",
                        DownloadCount = 341
                    }
                }
            });
            handler.Content[secondary.Url] = Index(new
            {
                plugins = new[]
                {
                    new { manifest = Manifest(root.Id, "3.0"), downloadUrl = "https://second.invalid/clock", downloadMd5 = Convert.ToHexString(MD5.HashData(clock)) },
                    new { manifest = dependency, downloadUrl = "https://second.invalid/shared", downloadMd5 = Convert.ToHexString(MD5.HashData(shared)) }
                }
            });
            handler.Content["https://mirror.invalid/clock.omls-plugin"] = clock;
            handler.Content["https://mirror.invalid/README.md"] = Encoding.UTF8.GetBytes("测试说明");
            handler.Content["https://second.invalid/shared"] = shared;
            var progress = new Recorder();
            var index = await client.LoadAsync([source, secondary], true, progress);
            Check(index.Errors.Count == 0 && index.Plugins.Count == 2 && progress.Last == 1, "Source merging failed.");
            Check(logger.Contains(LogLevel.Debug, "当前镜像主机 mirror.invalid") &&
                  logger.Contains(LogLevel.Debug, "1 项 ID 重复") &&
                  logger.Contains(LogLevel.Information, "合并后 2 个插件"), "Missing source or merge diagnostics.");
            var plugin = index.Plugins[root.Id];
            Check(plugin.Source == source && plugin.Manifest.Version == root.Version &&
                  plugin.DownloadUrl.Host == "mirror.invalid" && plugin.Icon?.Host == "mirror.invalid" &&
                  plugin.DownloadCount == 341 && index.Mirrors[source].Length == 2 &&
                  long.TryParse(handler.Requests[0].Split('=').Last(), out _) && plugin.IsUpdateFor(Manifest(root.Id, "1.0")),
                "The displayed metadata and download do not share a source and mirror.");
            Check(plugin.Readme != null && await client.LoadReadmeAsync(plugin.Readme, default) == "测试说明",
                "The README did not use the selected mirror.");

            var plan = index.ResolveInstallPlan([plugin.Manifest], []);
            Check(plan.Select(manifest => manifest.Id).SequenceEqual([dependency.Id, root.Id]),
                "A required dependency was not installed first.");
            Check(index.ResolveInstallPlan([plugin.Manifest], [dependency]).Count == 1,
                "An installed dependency would be downloaded again.");
            Throws(() => index.ResolveInstallPlan([Manifest("missing", "1.0", "missing.a")], []));
            Throws(() => index.ResolveInstallPlan([Manifest("a", "1.0", "b"), Manifest("b", "1.0", "a")], []));
            Throws(() => index.ResolveInstallPlan([root, root], []));
            var incompatible = Manifest("another", "1.0", dependency.Id);
            incompatible.Dependencies[0].Version = "5.0";
            Throws(() => index.ResolveInstallPlan([incompatible], [dependency]));

            var catalog = new PluginCatalog(directory.FullName);
            foreach (var item in plan)
            {
                using var target = new MemoryStream();
                await client.DownloadAsync(index.Plugins[item.Id], target, progress);
                Check(progress.Last == 1 && target.Position == 0, "Download was not ready for staging.");
                await catalog.StageInstallAsync(target);
            }
            Check(catalog.GetPendingInstalls().Count == 2 && Directory.GetFiles(catalog.PackagesPath, "*.omls-plugin").Length == 2,
                "Market packages should use the local installation queue.");
            catalog.PrepareStartup();
            Check(catalog.ReadActive().Select(p => p.Manifest.Id).ToHashSet().SetEquals([root.Id, dependency.Id]),
                "Installing plugins must preserve the case of their IDs.");

            var before = handler.Requests.Count;
            var cached = await client.LoadAsync([source with { Mirror = "main" }], false);
            Check(handler.Requests.Count == before && cached.Plugins[root.Id].DownloadUrl.Host == "main.invalid",
                "A cache reload accessed the network or ignored the selected mirror.");
            var cleared = await client.LoadAsync([], true);
            Check(cleared.Plugins.Count == 0 && handler.Requests.Count == before,
                "Removed sources should no longer be queried or listed.");
            handler.Content["https://first.invalid/index.zip"] = [0x41, 0x42];
            var fallback = await client.LoadAsync([source, secondary], true);
            Check(fallback.Errors.Count != 0 && fallback.Plugins[root.Id].Source == source,
                "A malformed response displaced the last valid cached index.");
            Check(logger.Contains(LogLevel.Warning, "解压索引失败") &&
                  logger.Contains(LogLevel.Information, "已回退到上次可用缓存"), "Missing index cache fallback log.");

            using var invalid = new MemoryStream();
            await RejectDownloadAsync(plugin with { Checksum = new string('0', 64) });
            await RejectDownloadAsync(plugin with { Manifest = Manifest("misdirected", "2.0") });
            await RejectDownloadAsync(plugin with { Manifest = Manifest(root.Id, root.Version) });
            var renamed = Manifest(root.Id, root.Version, dependency.Id);
            renamed.Name = "different publisher label";
            await RejectDownloadAsync(plugin with { Manifest = renamed });
            Check(logger.Contains(LogLevel.Information, "插件 example.Clock 下载完成") &&
                  logger.Contains(LogLevel.Error, "校验下载摘要失败") &&
                  logger.Contains(LogLevel.Error, "核对插件包清单失败"), "Missing plugin download diagnostics.");

            await CheckIncompatibleApiAsync(client, handler);
            await CheckMixedIdentifiersAsync(client, handler);
            Check(logger.Contains(LogLevel.Information, "展示 9 项（API 兼容 8，API 不兼容 1）") &&
                  logger.Contains(LogLevel.Warning, "ID 无效 3") &&
                  !logger.Contains(LogLevel.Warning, "解析索引失败"), "Incorrect index rejection diagnostics.");
            var unavailable = await client.LoadAsync([new PluginSource("https://missing.invalid/private-key?auth=secret")], true);
            Check(unavailable.Errors.Count == 1 && logger.Contains(LogLevel.Warning, "HTTP 404"),
                "The source failure did not include its HTTP status.");
            Check(!logger.Text.Contains("secret") && !logger.Text.Contains("private-key") &&
                  !logger.Text.Contains("../invalid") && !logger.Text.Contains(directory.FullName),
                "Source credentials, package paths or raw invalid IDs reached the log.");
            Console.WriteLine("PASS: plugin market diagnostics and log redaction");
            Console.WriteLine("PASS: offline market, multiple sources, cache recovery, mirrors, update plan, checksums and staging");

            async Task RejectDownloadAsync(MarketPlugin item)
            {
                try { await client.DownloadAsync(item, invalid); }
                catch (InvalidDataException) { return; }
                throw new InvalidOperationException("A broken checksum or mismatched manifest was accepted.");
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static async Task CheckIncompatibleApiAsync(PluginMarketClient client, IndexServer handler)
    {
        var source = new PluginSource("https://mixed.invalid/index.zip");
        var newer = Manifest("example.new", "3.0");
        newer.ApiVersion = "1.8.0.0";
        var different = Manifest("example.other", "2.0");
        different.ApiVersion = "2.0.0.0";
        var compatible = Manifest("example.compatible", "1.0");
        compatible.ApiVersion = "1.0.0.0";
        var managed = Manifest("example.managed", "1.0");
        managed.ApiVersion = "1.1.0.0";
        var editor = Manifest("example.editor", "1.0");
        editor.ApiVersion = "1.2.0.0";
        var lifecycle = Manifest("example.lifecycle", "1.0");
        lifecycle.ApiVersion = "1.3.0.0";
        var tools = Manifest("example.tools", "1.0");
        tools.ApiVersion = "1.4.0.0";
        var search = Manifest("example.search", "1.0");
        search.ApiVersion = "1.5.0.0";
        var drivers = Manifest("example.drivers", "1.0");
        drivers.ApiVersion = "1.6.0.0";
        var routes = Manifest("example.routes", "1.0");
        routes.ApiVersion = "1.7.0.0";
        static byte[] CreateIndex(params PluginManifest[] manifests) => Index(new
        {
            Plugins = manifests.Select(manifest => new
            {
                Manifest = manifest,
                DownloadUrl = $"https://mixed.invalid/{manifest.Id}.omls-plugin",
                DownloadSha256 = new string('0', 64)
            })
        });

        handler.Content[source.Url] = CreateIndex(compatible, managed, editor, lifecycle, tools, search, drivers, routes, different);
        var mixed = await client.LoadAsync([source], true);
        Check(mixed.Errors.Count == 0 && mixed.Plugins.Count == 9 && mixed.Plugins[routes.Id].IsApiCompatible &&
              mixed.Plugins[drivers.Id].IsApiCompatible &&
              mixed.Plugins[tools.Id].IsApiCompatible && mixed.Plugins[search.Id].IsApiCompatible &&
              mixed.Plugins[compatible.Id].IsApiCompatible && mixed.Plugins[managed.Id].IsApiCompatible &&
              mixed.Plugins[editor.Id].IsApiCompatible && mixed.Plugins[lifecycle.Id].IsApiCompatible &&
              mixed.Plugins[different.Id].ApiIncompatibilityReason?.Contains("主版本不同") == true,
            "An API mismatch should be visible without becoming a source error.");

        handler.Content[source.Url] = CreateIndex(newer, different);
        var index = await client.LoadAsync([source], true);
        var requests = handler.Requests.Count;
        var cached = await client.LoadAsync([source], false);
        Check(index.Errors.Count == 0 && cached.Errors.Count == 0 && cached.Plugins.Count == 2 &&
              cached.Plugins.Values.All(p => !p.IsApiCompatible) && cached.Mirrors.ContainsKey(source),
            "A source containing only incompatible plugins should replace its previous cache.");

        var plugin = cached.Plugins[newer.Id];
        var installed = Manifest(newer.Id, "1.0");
        Check(plugin.ApiIncompatibilityReason is { } reason && reason.Contains(newer.ApiVersion) &&
              reason.Contains(PluginManifest.CurrentApiVersion) && reason.Contains("高于") &&
              !plugin.IsUpdateFor(installed), "Wrong API explanation or incompatible update offered.");
        Throws(() => cached.ResolveInstallPlan([plugin.Manifest], []));
        var dependent = Manifest("example.dependent", "1.0", newer.Id);
        Throws(() => cached.ResolveInstallPlan([dependent], []));
        Check(cached.ResolveInstallPlan([dependent], [installed]).Single() == dependent,
            "A compatible installed dependency should still satisfy the plan.");

        using var package = new MemoryStream(Package(newer));
        Throws(() => PluginCatalog.InspectPackage(package));
        using var destination = new MemoryStream();
        destination.WriteByte(42);
        try
        {
            await client.DownloadAsync(plugin, destination);
            throw new InvalidOperationException("Incompatible download allowed.");
        }
        catch (InvalidDataException error)
        {
            Check(error.Message.Contains(newer.ApiVersion) && handler.Requests.Count == requests && destination.Length == 1,
                "An incompatible download must fail before issuing a request or writing the destination.");
        }
        Console.WriteLine("PASS: incompatible market metadata stays visible but cannot install, download or update");
    }

    private static async Task CheckMixedIdentifiersAsync(PluginMarketClient client, IndexServer handler)
    {
        var source = new PluginSource("https://identifiers.invalid/index.zip");
        static object Entry(object? id) => new
        {
            Manifest = new
            {
                Id = id,
                Name = "Sample",
                Version = "1.0",
                ApiVersion = PluginManifest.CurrentApiVersion,
                EntranceAssembly = "Test.dll"
            },
            DownloadUrl = "{root}/package.omls-plugin",
            DownloadSha256 = new string('0', 64)
        };

        handler.Content[source.Url] = Index(new
        {
            DownloadMirrors = new { main = "https://download.invalid" },
            Plugins = new[]
            {
                Entry("first.valid"),
                Entry("../invalid"),
                Entry(42),
                Entry(null),
                new { Manifest = new { Id = "bad.dependency", Dependencies = new[] { new { Id = false } } } },
                new { DownloadUrl = "https://download.invalid/no-manifest" },
                Entry("last.valid")
            }
        });
        foreach (var refresh in new[] { true, false })
        {
            var index = await client.LoadAsync([source], refresh);
            Check(index.Plugins.Keys.Order().SequenceEqual(["first.valid", "last.valid"]) &&
                  index.Mirrors.ContainsKey(source) && index.Errors.Count == 5 &&
                  index.Plugins["last.valid"].DownloadUrl.Host == "download.invalid",
                $"A bad plugin ID invalidated other entries (refresh={refresh}): {string.Join(", ", index.Errors)}");
        }
        handler.Content[source.Url] = Index(new { Plugins = new[] { Entry(42) } });
        var fallback = await client.LoadAsync([source], true);
        Check(fallback.Plugins.Count == 2 && fallback.Errors.Count > 0,
            "An entirely invalid response should fall back to the last usable index.");
        Console.WriteLine("PASS: invalid plugin identifiers are isolated during refresh and cache reload");
    }

    private static PluginManifest Manifest(string id, string version, string? dependency = null) => new()
    {
        Id = id,
        Name = id,
        Version = version,
        ApiVersion = PluginManifest.CurrentApiVersion,
        EntranceAssembly = "Test.dll",
        Dependencies = dependency == null ? [] : [new PluginDependency { Id = dependency }]
    };

    private static byte[] Package(PluginManifest manifest)
    {
        var text = $"id: {manifest.Id}\nname: {manifest.Name}\nversion: '{manifest.Version}'\n" +
                   $"apiVersion: '{manifest.ApiVersion}'\nentranceAssembly: Test.dll\n";
        if (manifest.Dependencies.Count != 0)
        {
            text += $"dependencies:\n  - id: {manifest.Dependencies[0].Id}\n";
        }
        return Archive((PluginManifest.FileName, Encoding.UTF8.GetBytes(text)), ("Test.dll", [0]));
    }

    private static byte[] Index(object document) => Archive(("index.v2.json", JsonSerializer.SerializeToUtf8Bytes(document)));

    private static byte[] Archive(params (string Name, byte[] Bytes)[] entries)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            foreach (var entry in entries)
            {
                using var output = zip.CreateEntry(entry.Name).Open();
                output.Write(entry.Bytes);
            }
        }
        return stream.ToArray();
    }

    private static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    private static void Throws(Action action)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("Expected invalid plugin data to be rejected.");
    }

    private sealed class Recorder : IProgress<double>
    {
        public double Last { get; private set; }
        public void Report(double value) => Last = value;
    }

    private sealed class IndexServer : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];
        public Dictionary<string, byte[]> Content { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(request.RequestUri!.AbsoluteUri);
            var key = request.RequestUri.GetLeftPart(UriPartial.Path);
            return Task.FromResult(Content.TryGetValue(key, out var bytes)
                ? new HttpResponseMessage { Content = new ByteArrayContent(bytes) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
