using System.IO.Compression;
using Microsoft.Extensions.Logging;

namespace OhMyLockScreen.Core.Plugins;

public sealed class PluginCatalog(string localStatePath, ILogger? logger = null)
{
    public const string PackageExtension = ".omls-plugin";
    private const long MaxPackageBytes = 512L * 1024 * 1024;
    private readonly string _state = Path.Combine(localStatePath, "PluginState");
    private readonly Lock _sync = new();
    private readonly List<PluginInfo> _plugins = [];
    private readonly List<string> _errors = [];

    public string RootPath { get; } = Path.Combine(localStatePath, "Plugins");
    public string ConfigsPath { get; } = Path.Combine(localStatePath, "PluginConfigs");
    public string PackagesPath { get; } = Path.Combine(localStatePath, "PluginPackages");
    public IReadOnlyList<PluginInfo> Plugins => _plugins;
    public IReadOnlyList<string> Errors => _errors;

    public static PluginInfo ReadPlugin(string directory)
    {
        using var file = File.OpenRead(PluginFiles.Resolve(directory, PluginManifest.FileName));
        var manifest = PluginManifest.Read(file);
        foreach (var entrance in Entrances(manifest))
        {
            if (!File.Exists(PluginFiles.Resolve(directory, entrance)))
            {
                throw new InvalidDataException($"插件缺少入口程序集 {entrance}。");
            }
        }
        return new PluginInfo(manifest, Path.GetFullPath(directory));
    }

    private static IEnumerable<string> Entrances(PluginManifest manifest)
    {
        yield return manifest.EntranceAssembly;
        if (!string.IsNullOrEmpty(manifest.FutarinoAssemblyEntrance))
        {
            yield return manifest.FutarinoAssemblyEntrance;
        }
    }

    public static PluginManifest InspectPackage(Stream stream)
    {
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        return ValidatePackage(archive);
    }

    private static PluginManifest ValidatePackage(ZipArchive archive)
    {
        if (archive.Entries.Count is 0 or > 8192)
        {
            throw new InvalidDataException("插件包文件数量无效。");
        }

        long remaining = MaxPackageBytes;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in archive.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            PluginFiles.ValidateRelativePath(name.TrimEnd('/'));
            if (!names.Add(name) || (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0 ||
                (entry.ExternalAttributes >> 16 & 0xf000) == 0xa000 || entry.Length > remaining)
            {
                throw new InvalidDataException("插件包包含重复文件、链接或过大的文件。");
            }
            remaining -= entry.Length;
        }

        var manifestEntry = archive.GetEntry(PluginManifest.FileName)
            ?? throw new InvalidDataException("插件包根目录中没有 manifest.yml。");
        using var input = manifestEntry.Open();
        var manifest = PluginManifest.Read(input);
        if (Entrances(manifest).Any(path => !names.Contains(path.Replace('\\', '/'))))
        {
            throw new InvalidDataException("插件包中的入口程序集不完整。");
        }

        return manifest;
    }

    public async Task<PluginManifest> StageInstallAsync(Stream stream, CancellationToken token = default)
    {
        string? temporary = null;
        try
        {
            PluginFiles.RejectLink(PackagesPath);
            Directory.CreateDirectory(PackagesPath);
            temporary = Path.Combine(PackagesPath, Path.GetRandomFileName());
            PluginManifest manifest;
            await using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite,
                             FileShare.None, 81920, FileOptions.Asynchronous))
            {
                var buffer = new byte[81920];
                int count;
                while ((count = await stream.ReadAsync(buffer, token).ConfigureAwait(false)) != 0)
                {
                    if (file.Position + count > MaxPackageBytes)
                    {
                        throw new InvalidDataException("插件包超过大小限制。");
                    }
                    await file.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                }
                file.Position = 0;
                manifest = InspectPackage(file);
            }
            token.ThrowIfCancellationRequested();
            lock (_sync)
            {
                var existing = _plugins.Find(p => p.Manifest.Id == manifest.Id);
                if (existing?.IsUninstalling == true)
                {
                    throw new InvalidOperationException("请先撤销移除操作。");
                }
                File.Move(temporary, PackagePath(manifest.Id), true);
                existing?.RestartRequired = true;
            }
            logger?.LogInformation("已暂存插件 {PluginId}，版本 {Version}，等待重启安装", manifest.Id, Version.Parse(manifest.Version));
            return manifest;
        }
        catch (Exception error) when (!token.IsCancellationRequested)
        {
            logger?.LogWarning("暂存插件包失败，异常类型 {ErrorType}", error.GetType().Name);
            throw;
        }
        finally
        {
            if (temporary != null) File.Delete(temporary);
        }
    }

    public IReadOnlyList<PluginManifest> GetPendingInstalls()
    {
        lock (_sync)
        {
            List<PluginManifest> pending = [];
            if (Directory.Exists(PackagesPath))
            {
                foreach (var path in Directory.EnumerateFiles(PackagesPath, "*" + PackageExtension))
                {
                    try
                    {
                        PluginFiles.RejectLink(path);
                        using var file = File.OpenRead(path);
                        pending.Add(InspectPackage(file));
                    }
                    catch (Exception error)
                    {
                        var message = $"{Path.GetFileName(path)}：{error.Message}";
                        if (!_errors.Contains(message))
                        {
                            logger?.LogWarning("无法读取待安装插件 {PluginId}，异常类型 {ErrorType}",
                                PluginManifest.LogId(Path.GetFileNameWithoutExtension(path)), error.GetType().Name);
                            _errors.Add(message);
                        }
                    }
                }
            }
            return pending;
        }
    }

    // 只在本轮第一个 UWP 客户端启动时提交待办。Desktop 和重新连接的编辑器共用已生效版本。
    internal FileStream JoinRuntime(bool desktop)
    {
        Directory.CreateDirectory(_state);
        PluginFiles.RejectLink(_state);
        var path = PluginFiles.Resolve(_state, "runtime.lock");
        if (!desktop)
        {
            FileStream? exclusive = null;
            try
            {
                exclusive = File.Open(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException e) when ((e.HResult & 0xffff) is 32 or 33)
            {
                // 另一个进程仍在使用当前插件。
            }

            if (exclusive != null)
            {
                using (exclusive) PrepareStartup();
                return File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            }
        }

        var lease = File.Open(path, FileMode.OpenOrCreate, FileAccess.Read, FileShare.Read);
        try
        {
            _plugins.AddRange(ReadActive());
            return lease;
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    internal void ReadPendingChanges()
    {
        if (!Directory.Exists(RootPath)) return;
        foreach (var directory in Directory.EnumerateDirectories(RootPath))
        {
            var id = Path.GetFileName(directory);
            if (!PluginManifest.IsValidId(id)) continue;
            var info = _plugins.Find(p => p.Manifest.Id == id);
            if (info == null)
            {
                try
                {
                    info = ReadPlugin(directory);
                    if (info.Manifest.Id != id) continue;
                    info.IsEnabled = false;
                    _plugins.Add(info);
                }
                catch (Exception e)
                {
                    logger?.LogWarning(e, "无法读取停用插件 {PluginId}", id);
                    continue;
                }
            }

            bool enabled = !File.Exists(Marker(id, "disabled"));
            info.IsUninstalling = File.Exists(Marker(id, "uninstall"));
            info.RestartRequired = info.IsUninstalling || info.IsEnabled != enabled || File.Exists(PackagePath(id));
            info.IsEnabled = enabled;
        }
    }

    public void PrepareStartup()
    {
        lock (_sync)
        {
            _plugins.Clear();
            _errors.Clear();
            try
            {
                foreach (var directory in new[] { RootPath, PackagesPath, _state })
                {
                    PluginFiles.RejectLink(directory);
                    Directory.CreateDirectory(directory);
                }
                var ids = Directory.EnumerateDirectories(RootPath).Select(Path.GetFileName)
                    .Concat(Directory.EnumerateFiles(PackagesPath, "*" + PackageExtension)
                        .Select(Path.GetFileNameWithoutExtension))
                    .Concat(Directory.EnumerateDirectories(_state, "*.old").Select(Path.GetFileNameWithoutExtension))
                    .OfType<string>().Where(PluginManifest.IsValidId).Distinct().Order().ToArray();
                foreach (var id in ids)
                {
                    ProcessPlugin(id);
                }
                var active = PluginFiles.Resolve(_state, "active.txt");
                var temporary = Path.Combine(_state, Path.GetRandomFileName());
                File.WriteAllLines(temporary, _plugins.Where(p => p.IsEnabled && p.Error == null).Select(p => p.Manifest.Id));
                File.Move(temporary, active, true);
                logger?.LogDebug("插件扫描完成，共 {Total} 个，启用 {Enabled} 个，异常 {Failed} 个",
                    _plugins.Count, _plugins.Count(p => p.IsEnabled), _plugins.Count(p => p.Error != null));
            }
            catch (Exception error)
            {
                logger?.LogError("准备插件启动清单失败，异常类型 {ErrorType}", error.GetType().Name);
                _errors.Add(error.Message);
            }
        }
    }

    // FutariNo 重连只读启动时的生效列表，不能应用当前会话中的待办操作。
    public IReadOnlyList<PluginInfo> ReadActive()
    {
        var active = PluginFiles.Resolve(_state, "active.txt");
        if (!File.Exists(active))
        {
            return [];
        }
        PluginFiles.RejectLink(RootPath);
        List<PluginInfo> plugins = [];
        foreach (var id in File.ReadLines(active).Where(PluginManifest.IsValidId).Distinct())
        {
            try
            {
                var info = ReadPlugin(PluginFiles.Resolve(RootPath, id));
                if (info.Manifest.Id == id)
                {
                    plugins.Add(info);
                }
                else
                {
                    logger?.LogWarning("跳过插件 {PluginId}，目录与清单标识不一致", id);
                }
            }
            catch (Exception error)
            {
                logger?.LogWarning("读取已启用插件 {PluginId} 失败，异常类型 {ErrorType}", id, error.GetType().Name);
                _errors.Add($"{id}：{error.Message}");
            }
        }
        return plugins;
    }

    private void ProcessPlugin(string id)
    {
        var operation = "准备插件目录";
        try
        {
            var current = PluginFiles.Resolve(RootPath, id);
            var old = PluginFiles.Resolve(_state, id + ".old");
            var staging = PluginFiles.Resolve(_state, id + ".new");
            var remove = Marker(id, "uninstall");
            var disabled = Marker(id, "disabled");
            var package = PackagePath(id);

            // 在旧目录改名后中止的更新，先恢复上一个完整版本。
            if (!Directory.Exists(current) && Directory.Exists(old))
            {
                Directory.Move(old, current);
                logger?.LogWarning("检测到更新中断，已恢复插件 {PluginId} 的旧版本", id);
            }
            DeleteDirectory(staging);
            DeleteDirectory(old);
            if (File.Exists(remove))
            {
                operation = "卸载";
                File.Delete(package);
                DeleteDirectory(current);
                File.Delete(disabled);
                File.Delete(remove);
                logger?.LogInformation("已卸载插件 {PluginId}", id);
                return;
            }
            if (File.Exists(package))
            {
                operation = Directory.Exists(current) ? "更新" : "安装";
                logger?.LogDebug("正在{Operation}插件 {PluginId}", operation, id);
                try
                {
                    Extract(package, id, staging);
                    if (Directory.Exists(current))
                    {
                        Directory.Move(current, old);
                    }
                    try
                    {
                        Directory.Move(staging, current);
                    }
                    catch
                    {
                        if (Directory.Exists(old))
                        {
                            operation = "回滚更新";
                            Directory.Move(old, current);
                            operation = "更新";
                            logger?.LogWarning("已回滚插件 {PluginId} 的更新", id);
                        }
                        throw;
                    }
                    logger?.LogInformation("插件 {PluginId} {Operation}完成", id, operation);
                    operation = "清理安装文件";
                    File.Delete(package);
                    DeleteDirectory(old);
                }
                catch (Exception error)
                {
                    _errors.Add($"{id} 安装失败：{error.Message}");
                    if (!Directory.Exists(current))
                    {
                        throw;
                    }
                    logger?.LogWarning("插件 {PluginId} {Operation}失败，保留当前版本，异常类型 {ErrorType}",
                        id, operation, error.GetType().Name);
                }
            }
            operation = "读取清单";
            var info = ReadPlugin(current);
            if (info.Manifest.Id != id)
            {
                throw new InvalidDataException("插件目录名称与清单标识不一致。");
            }
            info.IsEnabled = !File.Exists(disabled);
            _plugins.Add(info);
        }
        catch (Exception error)
        {
            logger?.LogError("插件 {PluginId} {Operation}失败，异常类型 {ErrorType}", id, operation, error.GetType().Name);
            _plugins.Add(new PluginInfo(new PluginManifest { Id = id, Name = id }, Path.Combine(RootPath, id))
            {
                Error = error.Message,
                IsEnabled = false
            });
        }
    }

    private static void DeleteDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            PluginFiles.RejectLink(path);
            Directory.Delete(path, recursive: true);
        }
    }

    private static void Extract(string package, string id, string staging)
    {
        using var archive = ZipFile.OpenRead(package);
        if (ValidatePackage(archive).Id != id)
        {
            throw new InvalidDataException("待安装文件与插件标识不一致。");
        }
        Directory.CreateDirectory(staging);
        foreach (var entry in archive.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            if (name.EndsWith('/'))
            {
                continue;
            }
            var path = PluginFiles.Resolve(staging, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            entry.ExtractToFile(path);
        }
        ReadPlugin(staging);
    }

    private string PackagePath(string id) => PluginFiles.Resolve(PackagesPath, id + PackageExtension);
    private string Marker(string id, string suffix) => PluginFiles.Resolve(_state, $"{id}.{suffix}");

    public void SetEnabled(string id, bool enabled) => ChangeState(id, "disabled", !enabled);
    public void SetUninstall(string id, bool uninstall) => ChangeState(id, "uninstall", uninstall);

    private void ChangeState(string id, string suffix, bool set)
    {
        lock (_sync)
        {
            var plugin = _plugins.Single(p => p.Manifest.Id == id);
            var path = Marker(id, suffix);
            if (set)
            {
                File.WriteAllText(path, "");
            }
            else
            {
                File.Delete(path);
            }
            if (suffix == "disabled")
            {
                plugin.IsEnabled = !set;
                logger?.LogInformation("插件 {PluginId} 启用状态已设为 {Enabled}", PluginManifest.LogId(id), plugin.IsEnabled);
            }
            else
            {
                plugin.IsUninstalling = set;
                logger?.LogInformation("插件 {PluginId} 待卸载状态已设为 {PendingUninstall}", PluginManifest.LogId(id), set);
            }
            plugin.RestartRequired = plugin.IsUninstalling || plugin.IsEnabled != plugin.IsLoaded || File.Exists(PackagePath(id));
        }
    }

    public async Task ExportAsync(string id, Stream destination, CancellationToken token = default)
    {
        var plugin = _plugins.Single(p => p.Manifest.Id == id);
        await using var archive = new ZipArchive(destination, ZipArchiveMode.Create, leaveOpen: true);
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
        foreach (var file in Directory.EnumerateFiles(plugin.DirectoryPath, "*", options))
        {
            token.ThrowIfCancellationRequested();
            var relative = Path.GetRelativePath(plugin.DirectoryPath, file);
            var path = PluginFiles.Resolve(plugin.DirectoryPath, relative);
            var entry = archive.CreateEntry(relative.Replace('\\', '/'));
            await using var source = File.OpenRead(path);
            await using var output = await entry.OpenAsync(token).ConfigureAwait(false);
            await source.CopyToAsync(output, token).ConfigureAwait(false);
        }
    }
}
