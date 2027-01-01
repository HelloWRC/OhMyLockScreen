using System.Collections.ObjectModel;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using OhMyLockScreen.Core.Helpers.Serialization;
using OhMyLockScreen.Core.Models;

namespace OhMyLockScreen.Core.Helpers;

/// <summary>JSON 配置读写，沿用 ClassIsland 的加载备份与错误记录约定。</summary>
public class ConfigureFileHelper
{
    private sealed record SerializationSettings(
        JsonSerializerOptions Compact,
        JsonSerializerOptions Indented,
        Func<Type, bool>? UseNullDefault);

    private static readonly Lock SerializationLock = new();
    private static Action<JsonSerializerOptions>? _configureOptions;
    private static volatile SerializationSettings _settings = CreateSettings(null, null);

    /// <summary>替换当前进程的配置序列化扩展。多态类型注册后会重新应用扩展。</summary>
    public static void ConfigureSerialization(
        Action<JsonSerializerOptions> configureOptions,
        Func<Type, bool>? useNullDefault = null)
    {
        ArgumentNullException.ThrowIfNull(configureOptions);
        lock (SerializationLock)
        {
            _settings = CreateSettings(configureOptions, useNullDefault);
            _configureOptions = configureOptions;
        }
    }

    internal static void InvalidateSerializerOptions()
    {
        lock (SerializationLock)
        {
            _settings = CreateSettings(_configureOptions, _settings.UseNullDefault);
        }
    }

    private static SerializationSettings CreateSettings(
        Action<JsonSerializerOptions>? configureOptions, Func<Type, bool>? useNullDefault)
    {
        var options = new JsonSerializerOptions
        {
            TypeInfoResolver = AutoJsonPolymorphicRegistrationHelper.CreateJsonTypeInfoResolver()
        };
        configureOptions?.Invoke(options);
        return new SerializationSettings(options, new JsonSerializerOptions(options) { WriteIndented = true }, useNullDefault);
    }

    // Do not cache a logger from a host that may have been disposed.
    private static ILogger? Logger => IAppHost.TryGetService<ILogger<ConfigureFileHelper>>();

    public static bool IsBackupEnabled { get; set; } = true;
    public static ObservableCollection<ConfigError> Errors { get; } = new();

    /// <summary>读取失败时抛出异常；启用备份时，先尝试恢复有效的备份。</summary>
    public static T LoadConfigUnWrapped<T>(string path, bool? backupEnabled = null, bool isLoadingBackup = false) =>
        LoadFile<T>(path, backupEnabled, isLoadingBackup, requireBackupWrite: true);

    private static T LoadFile<T>(string path, bool? backupEnabled, bool isLoadingBackup, bool requireBackupWrite)
    {
        Logger?.LogInformation("读取 JSON 文件：{Path}", path);
        if (!File.Exists(path))
        {
            if (isLoadingBackup)
            {
                throw new FileNotFoundException("配置备份不存在。", path);
            }

            var config = CreateDefault<T>();
            SaveConfig(path, config);
            return config;
        }

        return LoadExistingConfig<T>(path, !isLoadingBackup && (backupEnabled ?? IsBackupEnabled),
            requireBackupWrite: requireBackupWrite);
    }

    /// <summary>仅加载已有文件，在生成或恢复备份前验证反序列化结果。</summary>
    internal static T LoadExistingConfig<T>(string path, bool useBackup, Action<T>? validate = null,
        bool requireBackupWrite = false)
    {
        T ReadValidated(Stream stream)
        {
            var config = ReadConfig<T>(stream, requireValue: true);
            validate?.Invoke(config);
            return config;
        }

        var backupPath = path + ".bak";
        using var source = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        T result;
        try
        {
            result = ReadValidated(source);
        }
        catch (Exception exception) when (useBackup && exception is not IOException
            && exception is not UnauthorizedAccessException && File.Exists(backupPath))
        {
            Logger?.LogWarning(exception, "读取 JSON 文件 {Path} 失败，尝试加载备份", path);
            using var backupStream = File.Open(backupPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var backup = ReadValidated(backupStream);
            CopyValidatedFile(backupStream, path, requireBackupWrite);
            RecordError(new ConfigError(path, 0, false, exception));
            return backup;
        }

        if (useBackup)
        {
            CopyValidatedFile(source, backupPath, requireBackupWrite);
        }
        return result;
    }

    private static void CopyValidatedFile(Stream source, string destination, bool required)
    {
        try
        {
            // 路径可能已被另一个写入者替换，必须复制刚刚校验过的快照。
            source.Position = 0;
            WriteSnapshot(destination, source.CopyTo);
        }
        catch (Exception exception) when (!required && exception is IOException or UnauthorizedAccessException)
        {
            // 保留已读出的有效配置，不能让一次备份失败把默认设置写回主文件。
            Logger?.LogWarning(exception, "无法同步配置备份：{Path}", destination);
        }
    }

    /// <summary>从流的当前位置读取；调用方负责流的生命周期。</summary>
    public static T LoadConfigUnWrapped<T>(Stream stream) => ReadConfig<T>(stream, requireValue: false);

    private static T ReadConfig<T>(Stream stream, bool requireValue)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, true, 1024, leaveOpen: true);
        var settings = _settings;
        return JsonSerializer.Deserialize<T>(reader.ReadToEnd(), settings.Compact)
            ?? (requireValue ? throw new JsonException("配置文档的根值不能为 null。") : CreateDefault<T>(settings));
    }

    /// <summary>读取及备份恢复均失败时，记录错误并返回默认配置。</summary>
    public static T LoadConfig<T>(string path, bool? backupEnabled = null, bool isLoadingBackup = false) =>
        LoadConfig<T>(path, out _, backupEnabled, isLoadingBackup);

    internal static T LoadConfig<T>(string path, out Exception? loadError, bool? backupEnabled = null,
        bool isLoadingBackup = false)
    {
        loadError = null;
        try
        {
            return LoadFile<T>(path, backupEnabled, isLoadingBackup, requireBackupWrite: false);
        }
        catch (Exception exception)
        {
            loadError = exception;
            Logger?.LogError(exception, "无法读取 JSON 文件 {Path}，已返回默认值", path);
            RecordError(new ConfigError(path, 1, true, exception));
            return CreateDefault<T>();
        }
    }

    public static T LoadConfig<T>(Stream stream)
    {
        try
        {
            return LoadConfigUnWrapped<T>(stream);
        }
        catch (Exception exception)
        {
            Logger?.LogError(exception, "无法从流中读取 JSON 文件，已返回默认值");
            RecordError(new ConfigError("<stream>", 1, true, exception));
            return CreateDefault<T>();
        }
    }

    /// <summary>写入配置；保留上次成功加载时的备份，写入失败时抛出异常。</summary>
    public static void SaveConfig<T>(string path, T o) => SaveConfig(path, o, false);

    public static void SaveConfig<T>(string path, T o, bool writeIndented)
    {
        Logger?.LogInformation("写入 JSON 文件：{Path}", path);
        if (Directory.Exists(path))
        {
            throw new UnauthorizedAccessException("配置文件路径指向目录。");
        }

        var json = JsonSerializer.SerializeToUtf8Bytes(o, GetOptions(writeIndented));
        WriteSnapshot(path, stream => stream.Write(json));
    }

    private static void WriteSnapshot(string path, Action<Stream> write)
    {
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                write(stream);
                stream.Flush(flushToDisk: true);
            }

            ReplaceSnapshot(temporary, path);
        }
        catch
        {
            try
            {
                File.Delete(temporary);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Logger?.LogWarning(error, "无法清理临时配置文件");
            }
            throw;
        }
    }

    // 即使 Desktop 以 FileShare.Delete 打开旧快照，覆盖式移动仍可能被 Windows 拒绝。
    internal static void ReplaceSnapshot(string temporary, string path)
    {
        if (File.Exists(path))
        {
            // AppContainer 不一定能合并文件元数据，默认 Replace 在 LocalState 会返回 E_INVALIDARG。
            File.Replace(temporary, path, null, ignoreMetadataErrors: true);
        }
        else
        {
            File.Move(temporary, path);
        }
    }

    /// <summary>从当前位置写入并刷新；不关闭或截断调用方的流。</summary>
    public static void SaveConfig<T>(Stream stream, T o, bool writeIndented = false)
    {
        var json = JsonSerializer.Serialize(o, GetOptions(writeIndented));
        using var writer = new StreamWriter(stream, new UTF8Encoding(false), 1024, leaveOpen: true);
        writer.Write(json);
        writer.Flush();
        stream.Flush();
    }

    public static T CopyObject<T>(T o)
    {
        var settings = _settings;
        return JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(o, settings.Compact), settings.Compact)
               ?? CreateDefault<T>(settings);
    }

    private static T CreateDefault<T>(SerializationSettings? settings = null)
        => (settings ?? _settings).UseNullDefault?.Invoke(typeof(T)) == true ? default! : Activator.CreateInstance<T>();

    private static JsonSerializerOptions GetOptions(bool writeIndented)
        => writeIndented ? _settings.Indented : _settings.Compact;

    private static void RecordError(ConfigError error)
    {
        lock (Errors)
        {
            Errors.Add(error);
        }
    }
}
