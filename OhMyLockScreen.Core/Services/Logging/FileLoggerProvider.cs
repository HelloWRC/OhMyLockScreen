using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace OhMyLockScreen.Core.Services.Logging;

internal enum LogSource
{
    App,
    FutariNo
}

internal sealed partial class FileLoggerProvider : ILoggerProvider, ISupportExternalScope
{
    internal const string DirectoryName = "Logs";
#if DEBUG
    internal const LogLevel MinimumLevel = LogLevel.Trace;
#else
    internal const LogLevel MinimumLevel = LogLevel.Information;
#endif

    private readonly object _sync = new();
    private volatile StreamWriter? _writer;
    private IExternalScopeProvider _scopes = new LoggerExternalScopeProvider();

    internal Task ArchiveTask { get; } = Task.CompletedTask;

    internal FileLoggerProvider(string directory, TimeProvider clock, LogSource source)
    {
        var prefix = source switch
        {
            LogSource.App => "log.app-",
            LogSource.FutariNo => "log.futarino-",
            _ => throw new ArgumentOutOfRangeException(nameof(source))
        };

        try
        {
            Directory.CreateDirectory(directory);
            var timestamp = clock.GetLocalNow().ToString("yyyy-M-d-HH-mm-ss", CultureInfo.InvariantCulture);
            for (var number = 1; ; number++)
            {
                var path = Path.Combine(directory, $"{prefix}{timestamp}-{number}.log");
                if (File.Exists(path + ".gz")) continue;

                FileStream stream;
                try
                {
                    stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                }
                catch (IOException) when (File.Exists(path))
                {
                    // Another host may have created the same name in this second.
                    continue;
                }

                try
                {
                    _writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
                }
                catch
                {
                    stream.Dispose();
                    throw;
                }

                ArchiveTask = Task.Run(() =>
                {
                    var cutoff = clock.GetUtcNow().UtcDateTime.AddDays(-30);
                    ArchivePreviousLogs(directory, prefix, path, cutoff);
                    if (source == LogSource.App)
                    {
                        // 分进程命名前的日志均由主应用生成。
                        ArchivePreviousLogs(directory, "log-", path, cutoff);
                    }
                });
                break;
            }
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            Debug.WriteLine(ex);
        }
    }

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

    public void SetScopeProvider(IExternalScopeProvider scopeProvider) => _scopes = scopeProvider;

    private static bool IsFileError(Exception ex) => ex is IOException or UnauthorizedAccessException or System.Security.SecurityException;

    [GeneratedRegex(@"\A[0-9]{4}-[0-9]{1,2}-[0-9]{1,2}-[0-9]{2}-[0-9]{2}-[0-9]{2}-[1-9][0-9]*\.log(?:\.gz)?\z")]
    private static partial Regex LogFileSuffix();

    private static void ArchivePreviousLogs(string directory, string prefix, string currentPath, DateTime cutoff)
    {
        try
        {
            foreach (var path in Directory.EnumerateFiles(directory, prefix + "*"))
            {
                var name = Path.GetFileName(path);
                if (path == currentPath || !name.StartsWith(prefix, StringComparison.Ordinal) ||
                    !LogFileSuffix().IsMatch(name.AsSpan(prefix.Length)))
                {
                    continue;
                }

                try
                {
                    ProcessPreviousLog(path, cutoff);
                }
                catch (Exception ex) when (IsFileError(ex))
                {
                    Debug.WriteLine(ex);
                }
            }
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            Debug.WriteLine(ex);
        }
    }

    private static void ProcessPreviousLog(string path, DateTime cutoff)
    {
        // FileShare.Delete lets us delete the source without first releasing the lock.
        using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Delete);
        var modified = File.GetLastWriteTimeUtc(path);
        if (modified < cutoff)
        {
            File.Delete(path);
            return;
        }

        var archive = path + ".gz";
        if (path.EndsWith(".gz", StringComparison.Ordinal) || File.Exists(archive)) return;

        var temporary = archive + ".tmp";
        var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (output)
            using (var gzip = new GZipStream(output, CompressionLevel.Optimal))
            {
                source.CopyTo(gzip);
            }

            File.SetLastWriteTimeUtc(temporary, modified);
            File.Move(temporary, archive);
        }
        finally
        {
            File.Delete(temporary);
        }
        File.Delete(path);
    }

    private void WriteLine(string entry)
    {
        lock (_sync)
        {
            try
            {
                _writer?.WriteLine(entry);
            }
            catch (Exception ex) when (IsFileError(ex))
            {
                Debug.WriteLine(ex);
                CloseWriter();
            }
        }
    }

    private void CloseWriter()
    {
        var writer = _writer;
        _writer = null;
        try
        {
            writer?.Dispose();
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            Debug.WriteLine(ex);
        }
    }

    public void Dispose()
    {
        lock (_sync) CloseWriter();
    }

    [GeneratedRegex(@"(\b(?:latitude|longitude)=)[+-]?(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+)(?:[eE][+-]?[0-9]+)?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Coordinates();

    internal static bool ContainsCoordinates(string? value) =>
        !string.IsNullOrEmpty(value) && Coordinates().IsMatch(value);

    internal static string RedactCoordinates(string value) =>
        Coordinates().Replace(value, "$1***");

    private sealed class FileLogger(FileLoggerProvider provider, string category) : ILogger
    {
        public bool IsEnabled(LogLevel level) => level is >= LogLevel.Trace and < LogLevel.None && provider._writer != null;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => provider._scopes.Push(state);

        public void Log<TState>(LogLevel level, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(level)) return;
            var scopes = new Stack<string>();
            provider._scopes.ForEachScope(static (scope, stack) => stack.Push($"{scope}=>"), scopes);
            var message = string.Concat(scopes) + formatter(state, exception);
            if (exception != null) message += Environment.NewLine + exception;
            provider.WriteLine($"{DateTime.Now}|{level}|{category}|{RedactCoordinates(message)}");
        }
    }
}
