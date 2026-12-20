using System.IO.Compression;
using Microsoft.Extensions.Logging;
using OhMyLockScreen;
using OhMyLockScreen.Core;
using OhMyLockScreen.Core.Services.Logging;
using Windows.ApplicationModel.Activation;
using Windows.Storage;

internal static class FileLoggingTests
{
    private static string DirectoryPath => Path.Combine(ApplicationData.Current.LocalFolder.Path, "Logs");

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    internal static async Task RunAsync(Func<string, Func<Task>, Task> run)
    {
        await run("Desktop and lock-screen activations share one flushed, filtered and masked log", async () =>
        {
            TestEnvironment.SeedCompletedOobe();
            Directory.CreateDirectory(Path.Combine(ApplicationData.Current.LocalFolder.Path, "Plugins", "test.incomplete"));
            var app = await LaunchEditorAsync(app => ReportUnhandled(app, "before-host"));
            var logger = IAppHost.GetRequiredService<ILoggerFactory>().CreateLogger("Verification");
            logger.LogInformation("editor-started");
            var lockView = new InfrastructureTests.ViewContext();
            lockView.Invoke(() => app.Activate(new ActivatedEventArgs(ActivationKind.LockScreen)));
            Check(lockView.Window.Content != null, "No lock-screen view.");
            lockView.Invoke(() => app.Activate(new ActivatedEventArgs(ActivationKind.LockScreenComponent)));
            lockView.Invoke(() => ReportUnhandled(app, "after-start"));
            using (logger.BeginScope("outer latitude=-1.5"))
            using (logger.BeginScope("inner"))
            {
                await Task.Yield();
                try { throw new InvalidOperationException("longitude=-2.5"); }
                catch (InvalidOperationException ex) { logger.LogError(ex, "lock-screen latitude={Value}", "+3.5"); }
            }
            if (logger.IsEnabled(LogLevel.Trace)) logger.LogTrace("trace-marker");
            Parallel.For(0, 250, n => logger.LogInformation("parallel:{Index}", n));

            var path = Directory.GetFiles(DirectoryPath, "log.app-*.log").Single();
            using (var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)))
            {
                var text = reader.ReadToEnd();
                Check(text.Split("|Error|OhMyLockScreen.Core.Plugins.PluginCatalog|插件 test.incomplete ").Length == 2,
                    "Pre-host plugin failures should appear exactly once in the application log.");
                var startup = text.Split(Environment.NewLine).Where(line => line.Contains($"|Information|OhMyLockScreen.App|OhMyLockScreen {App.AppVersionLong} 启动，生命周期："));
                Check(startup.Select(line => line.Split('：')[^1]).SequenceEqual(new[] { "场景管理器", "锁屏" }), "Incorrect version, severity, lifecycle or repeated startup message.");
                foreach (var markerText in new[] { "before-host", "after-start" })
                {
                    var expected = $"|Critical|OhMyLockScreen.App|应用发生未处理异常{Environment.NewLine}System.InvalidOperationException: {markerText}{Environment.NewLine}";
                    var parts = text.Split(expected);
                    Check(parts.Length == 2 && parts[1].Split(Environment.NewLine)[0].Contains(nameof(ReportUnhandled)),
                        "Expected one Critical entry with the original exception and its throw site.");
                }
                Check(text.Contains("|Information|Verification|editor-started") &&
                    text.Contains("|Error|Verification|inner=>outer latitude=***=>lock-screen latitude=***") &&
                    text.Contains("System.InvalidOperationException: longitude=***") && text.Contains(nameof(FileLoggingTests)),
                    "Missing formatted message, scopes or exception stack.");
                Check(!new[] { "-1.5", "-2.5", "+3.5" }.Any(text.Contains), "Leaked a coordinate.");
#if DEBUG
                Check(text.Contains("|Trace|Verification|trace-marker"), "Debug file did not receive Trace.");
#else
                Check(!text.Contains("trace-marker"), "Release file received Trace.");
#endif
                const string marker = "|Information|Verification|parallel:";
                var entries = text.Split(Environment.NewLine).Where(line => line.Contains(marker))
                    .Select(line => int.Parse(line.Split(marker)[1])).Order();
                Check(entries.SequenceEqual(Enumerable.Range(0, 250)), "Lost or interleaved concurrent entries.");
            }
            await app.ExitAsync();
            using var reopened = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        });

        foreach (var (source, prefix, other) in new[]
        {
            (LogSource.App, "log.app-", "log.futarino-"),
            (LogSource.FutariNo, "log.futarino-", "log.app-")
        })
        {
            await run($"{source} archives and expires only its own logs, without overwriting active files", async () =>
            {
                var clock = new FixedClock();
                var recent = Seed(clock, prefix + "2026-1-2-00-00-00-1.log", 30);
                var modified = File.GetLastWriteTimeUtc(recent);
                var expired = Seed(clock, prefix + "2026-1-1-00-00-00-1.log", 31);
                var expiredArchive = Seed(clock, prefix + "2026-1-1-00-00-00-2.log.gz", 31);
                var collision = Seed(clock, prefix + "2026-1-3-00-00-00-1.log", 2);
                var existingArchive = Seed(clock, Path.GetFileName(collision) + ".gz", 2);
                var uncompressible = Seed(clock, prefix + "2026-1-4-00-00-00-1.log", 2);
                Directory.CreateDirectory(uncompressible + ".gz.tmp");
                var busy = Seed(clock, prefix + "2026-1-5-00-00-00-1.log", 2);
                var existingTemp = Seed(clock, Path.GetFileName(busy) + ".gz.tmp", 2);
                var prior = Seed(clock, prefix + "2026-2-1-12-00-00-1.log.gz", 1);
                var untouched = new[]
                {
                    Seed(clock, other + "2026-1-2-00-00-00-1.log", 2),
                    Seed(clock, other + "2026-1-1-00-00-00-1.log", 31),
                    Seed(clock, other + "2026-1-1-00-00-00-2.log.gz", 31),
                    Seed(clock, "log-other.log", 90),
                    Seed(clock, "log.unknown-2026-1-1-00-00-00-1.log", 90),
                    Seed(clock, prefix + "other.log", 90),
                    Seed(clock, prefix + "2026-1-1-00-00-00-1.log.bak", 90),
                    existingArchive, existingTemp, prior
                };
                using var first = new FileLoggerProvider(DirectoryPath, clock, source);
                await first.ArchiveTask;
                using var second = new FileLoggerProvider(DirectoryPath, clock, source);
                await second.ArchiveTask;
                Check(File.Exists(Path.Combine(DirectoryPath, prefix + "2026-2-1-12-00-00-2.log")) &&
                    File.Exists(Path.Combine(DirectoryPath, prefix + "2026-2-1-12-00-00-3.log")), "Reused an active or archived name.");
                Check(!File.Exists(expired) && !File.Exists(expiredArchive), "Expired logs survived retention.");
                foreach (var path in untouched)
                {
                    Check(File.Exists(path) && File.ReadAllText(path) == Path.GetFileName(path), $"Maintenance changed {path}.");
                }
                Check(File.Exists(collision), "Archive collision destroyed the original log.");
                Check(File.Exists(busy) && !File.Exists(busy + ".gz"), "Temporary file collision lost the original log.");
                Check(File.Exists(uncompressible) && !File.Exists(uncompressible + ".gz"), "Failed compression lost the original file.");
                CheckArchive(recent, modified);
            });
        }

        await run("Only App maintains legacy unprefixed logs and archives", async () =>
        {
            var clock = new FixedClock();
            var recent = Seed(clock, "log-2026-1-2-00-00-00-1.log", 30);
            var modified = File.GetLastWriteTimeUtc(recent);
            var expired = Seed(clock, "log-2026-1-1-00-00-00-1.log", 31);
            var expiredArchive = Seed(clock, "log-2026-1-1-00-00-00-2.log.gz", 31);
            using var futariNo = new FileLoggerProvider(DirectoryPath, clock, LogSource.FutariNo);
            await futariNo.ArchiveTask;
            Check(File.Exists(recent) && !File.Exists(recent + ".gz") && File.Exists(expired) && File.Exists(expiredArchive),
                "FutariNo processed legacy logs.");
            using var app = new FileLoggerProvider(DirectoryPath, clock, LogSource.App);
            await app.ArchiveTask;
            CheckArchive(recent, modified);
            Check(!File.Exists(expired) && !File.Exists(expiredArchive), "App did not expire legacy logs.");
        });

        await run("Concurrent App and FutariNo writers allocate independent suffixes and redact both streams", async () =>
        {
            var clock = new FixedClock();
            var sources = new[] { LogSource.App, LogSource.FutariNo, LogSource.App, LogSource.FutariNo };
            var providers = await Task.WhenAll(sources.Select(source => Task.Run(() =>
                new FileLoggerProvider(DirectoryPath, clock, source))));
            try
            {
                await Task.WhenAll(providers.Select(provider => provider.ArchiveTask));
                var loggers = providers.Select((provider, index) => provider.CreateLogger(sources[index].ToString())).ToArray();
                Parallel.For(0, 400, index =>
                    loggers[index % loggers.Length].LogInformation("latitude=-1.5 entry:{Index}", index));
            }
            finally
            {
                foreach (var provider in providers) provider.Dispose();
            }

            foreach (var source in sources.Distinct())
            {
                var category = source.ToString();
                var prefix = $"log.{category.ToLowerInvariant()}-2026-2-1-12-00-00-";
                var files = Directory.GetFiles(DirectoryPath, prefix + "*.log").Order().ToArray();
                Check(files.Select(Path.GetFileName).SequenceEqual(new[] { prefix + "1.log", prefix + "2.log" }),
                    $"{category} did not reserve independent names for active writers.");
                var lines = files.SelectMany(File.ReadAllLines).ToArray();
                var marker = $"|Information|{category}|latitude=*** entry:";
                Check(lines.All(line => line.Contains(marker) && !line.Contains("-1.5")), $"Unexpected category or coordinate in {category}.");
                var entries = lines.Select(line => int.Parse(line.Split(marker)[1])).Order();
                var expected = Enumerable.Range(0, 400).Where(index => sources[index % sources.Length] == source);
                Check(entries.SequenceEqual(expected),
                    $"Lost, duplicated or mixed entries for {category}.");
            }
        });

        await run("An unusable log directory does not prevent activation or shutdown", async () =>
        {
            File.WriteAllText(DirectoryPath, "not a directory");
            var app = await LaunchEditorAsync();
            var log = IAppHost.GetRequiredService<ILoggerFactory>().CreateLogger("Failed");

            log.LogError("failed writer");
            Check(File.ReadAllText(DirectoryPath) == "not a directory", "Replaced an unrelated file.");
            await app.ExitAsync();
        });
    }

    private static string Seed(TimeProvider clock, string name, int ageDays)
    {
        var path = Path.Combine(Directory.CreateDirectory(DirectoryPath).FullName, name);
        File.WriteAllText(path, name);
        File.SetLastWriteTimeUtc(path, clock.GetUtcNow().UtcDateTime.AddDays(-ageDays));
        return path;
    }

    private static void CheckArchive(string path, DateTime modified)
    {
        Check(!File.Exists(path) && modified == File.GetLastWriteTimeUtc(path + ".gz"), "Lost original archive age.");
        using var gzip = new GZipStream(File.OpenRead(path + ".gz"), CompressionMode.Decompress);
        using var reader = new StreamReader(gzip);
        Check(reader.ReadToEnd() == Path.GetFileName(path), "Archive contents changed.");
    }

    private static void ReportUnhandled(App app, string message)
    {
        try
        {
            throw new InvalidOperationException(message);
        }
        catch (InvalidOperationException exception)
        {
            Check(app.RaiseUnhandledException(exception).Handled, "Unhandled exception bypassed the Toast handler.");
        }
    }

    private static async Task<App> LaunchEditorAsync(Action<App>? beforeLaunch = null)
    {
        var app = new App();
        var editor = new InfrastructureTests.ViewContext();
        LockScreenHosting.IsHosted = () => false;
        if (beforeLaunch != null) editor.Invoke(() => beforeLaunch(app));
        editor.Invoke(() => app.Launch(new LaunchActivatedEventArgs()));
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (editor.Window.Content == null)
        {
            Check(DateTime.UtcNow < deadline, "Desktop activation timed out.");
            editor.Drain();
            await Task.Delay(5);
        }
        return app;
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 2, 1, 12, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
