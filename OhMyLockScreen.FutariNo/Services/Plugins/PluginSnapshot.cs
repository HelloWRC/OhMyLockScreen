using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;
using OhMyLockScreen.Core.Plugins;

namespace OhMyLockScreen.FutariNo.Services.Plugins;

/// <summary>只对本进程创建的副本计算摘要并加载，包括后续按需解析的依赖。</summary>
internal sealed partial class PluginSnapshot : IDisposable
{
    private readonly string _directory;
    private readonly FileStream _lease;

    private PluginSnapshot(string root)
    {
        _directory = Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName;
        _lease = new FileStream(Path.Combine(_directory, ".lease"), FileMode.CreateNew, FileAccess.Write, FileShare.None);
    }

    internal PluginInfo Plugin { get; private set; } = null!;
    internal string Digest { get; private set; } = null!;

    internal static PluginSnapshot Capture(
        string pluginRoot, string snapshotRoot, string id, CancellationToken token)
    {
        if (!PluginManifest.IsValidId(id)) throw new InvalidDataException("插件 ID 无效。");
        var source = PluginFiles.Resolve(pluginRoot, id);
        var snapshot = new PluginSnapshot(snapshotRoot);
        try
        {
            var destination = Directory.CreateDirectory(Path.Combine(snapshot._directory, id)).FullName;
            snapshot.Digest = CopyAndHash(source, destination, token);
            snapshot.Plugin = PluginCatalog.ReadPlugin(destination);
            if (snapshot.Plugin.Manifest.Id != id ||
                string.IsNullOrEmpty(snapshot.Plugin.Manifest.FutarinoAssemblyEntrance))
            {
                throw new InvalidDataException("插件没有有效的 FutariNo 入口。");
            }
            return snapshot;
        }
        catch
        {
            snapshot.Dispose();
            throw;
        }
    }

    private static string CopyAndHash(string source, string destination, CancellationToken token)
    {
        // 在其他卷安装的 MSIX 可能将整个 LocalState 重定向到 WpSystem。
        // 只解析系统提供的根，下面的 Plugins、ID 和相对路径仍须逐段匹配。
        const uint readAttributes = 0x80;
        const uint backupSemantics = 0x02000000;
        var localState = Path.GetDirectoryName(Path.GetDirectoryName(source))!;
        using var anchor = CreateFileW(localState, readAttributes, FileShare.ReadWrite, 0,
            FileMode.Open, backupSemantics, 0);
        if (anchor.IsInvalid) throw new Win32Exception(Marshal.GetLastPInvokeError());
        var pathBuffer = new char[32768];
        var physicalSource = Path.Combine(FinalPath(anchor, pathBuffer), Path.GetRelativePath(localState, source));
        var pending = new Stack<string>();
        pending.Push(source);
        var entries = new SortedSet<string>(StringComparer.Ordinal);
        int count = 0;
        while (pending.TryPop(out var directory))
        {
            foreach (var path in Directory.EnumerateFileSystemEntries(directory))
            {
                token.ThrowIfCancellationRequested();
                if (++count > 8192) throw new InvalidDataException("插件文件过多。");
                var relative = Path.GetRelativePath(source, path);
                PluginFiles.Resolve(source, relative);
                if (Directory.Exists(path))
                {
                    entries.Add(relative + "/");
                    pending.Push(path);
                }
                else
                {
                    entries.Add(relative);
                }
            }
        }

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        Span<byte> size = stackalloc byte[sizeof(long)];
        long remaining = 512L * 1024 * 1024;
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            // 目录以斜线结尾，空目录与同名空文件也不能使用相同的授权。
            var name = Encoding.UTF8.GetBytes(entry.Replace('\\', '/'));
            BinaryPrimitives.WriteInt64LittleEndian(size, name.Length);
            hash.AppendData(size);
            hash.AppendData(name);
            var relative = entry.TrimEnd('/');
            var path = PluginFiles.Resolve(source, relative);
            var outputPath = PluginFiles.Resolve(destination, relative);
            if (entry.EndsWith('/'))
            {
                if (!Directory.Exists(path)) throw new DirectoryNotFoundException();
                Directory.CreateDirectory(outputPath);
                continue;
            }

            using var input = File.OpenRead(path);
            // 枚举与打开之间源路径可能被 UWP 替换。读取前核对已经打开的句柄。
            if (!string.Equals(FinalPath(input.SafeFileHandle, pathBuffer),
                    Path.Combine(physicalSource, relative), StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("插件文件实际路径与安装路径不符。");
            }
            var length = input.Length;
            if (length > remaining) throw new InvalidDataException("插件文件过大。");
            remaining -= length;

            Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
            using var output = new FileStream(outputPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            BinaryPrimitives.WriteInt64LittleEndian(size, length);
            hash.AppendData(size);
            while (length > 0)
            {
                token.ThrowIfCancellationRequested();
                var read = input.Read(buffer.AsSpan(0, (int)Math.Min(length, buffer.Length)));
                if (read == 0) throw new EndOfStreamException();
                output.Write(buffer.AsSpan(0, read));
                hash.AppendData(buffer, 0, read);
                length -= read;
            }
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static unsafe string FinalPath(SafeFileHandle file, char[] path)
    {
        fixed (char* pointer = path)
        {
            var count = GetFinalPathNameByHandleW(file, pointer, (uint)path.Length, 0);
            if (count == 0 || count >= path.Length) throw new InvalidDataException("无法解析插件文件路径。");
            return new string(path, 0, (int)count);
        }
    }

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFileW(
        string path, uint access, FileShare share, nint security, FileMode mode, uint flags, nint template);

    [LibraryImport("kernel32.dll")]
    private static unsafe partial uint GetFinalPathNameByHandleW(
        SafeFileHandle file, char* path, uint capacity, uint flags);

    public void Dispose()
    {
        _lease.Dispose();
        TryRemove(_directory);
    }

    internal static void RemoveStale(string root)
    {
        // 已加载的 DLL 可能到进程退出时才解除占用。
        foreach (var directory in Directory.EnumerateDirectories(root))
        {
            if (Guid.TryParseExact(Path.GetFileName(directory), "N", out _))
            {
                TryRemove(directory);
            }
        }
    }

    private static void TryRemove(string directory)
    {
        try
        {
            PluginFiles.RejectLink(directory);
            var lease = Path.Combine(directory, ".lease");
            if (File.Exists(lease))
            {
                using var claim = File.Open(lease, FileMode.Open, FileAccess.Write, FileShare.None);
            }
            Directory.Delete(directory, recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
