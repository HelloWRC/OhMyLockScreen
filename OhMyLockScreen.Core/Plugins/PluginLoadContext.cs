// SPDX-License-Identifier: LGPL-3.0-only
// Adapted from ClassIsland PluginLoadContext (upstream GPL-3.0, adapted with permission).
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;

namespace OhMyLockScreen.Core.Plugins;

internal sealed class PluginLoadContext : AssemblyLoadContext
{
    private readonly string _directory;
    private readonly string _entryDirectory;
    private readonly AssemblyDependencyResolver _resolver;
    private readonly IReadOnlyList<PluginLoadContext> _dependencies;

    public PluginLoadContext(PluginInfo info, string path, IReadOnlyList<PluginLoadContext> dependencies)
        : base($"Plugin:{info.Manifest.Id}")
    {
        _directory = info.DirectoryPath;
        _entryDirectory = Path.GetDirectoryName(path)!;
        _resolver = new AssemblyDependencyResolver(path);
        _dependencies = dependencies;
    }

    internal Assembly LoadManaged(string path)
    {
        // 不让运行时的文件映射占用安装文件或 FutariNo 的临时快照。
        using var file = File.OpenRead(path);
        return LoadFromStream(file);
    }

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        if (PluginAssemblyPolicy.IsShared(assemblyName.Name!))
        {
            return Default.LoadFromAssemblyName(assemblyName);
        }

        var visited = new HashSet<PluginLoadContext>();
        return ResolvePrivate(assemblyName, visited);
    }

    private Assembly? ResolvePrivate(AssemblyName name, HashSet<PluginLoadContext> visited)
    {
        if (!visited.Add(this))
        {
            return null;
        }
        var loaded = Assemblies.FirstOrDefault(a => AssemblyName.ReferenceMatchesDefinition(name, a.GetName()));
        if (loaded != null)
        {
            return loaded;
        }
        foreach (var dependency in _dependencies)
        {
            if (dependency.ResolvePrivate(name, visited) is { } match)
            {
                return match;
            }
        }

        var path = _resolver.ResolveAssemblyToPath(name);
        if (path == null && string.IsNullOrEmpty(name.CultureName))
        {
            path = PluginFiles.Resolve(_entryDirectory, name.Name + ".dll");
        }
        return CheckedPath(path) is { } local ? LoadManaged(local) : null;
    }

    protected override nint LoadUnmanagedDll(string unmanagedDllName)
    {
        var resolved = CheckedPath(_resolver.ResolveUnmanagedDllToPath(unmanagedDllName));
        if (resolved == null && Path.GetFileName(unmanagedDllName) == unmanagedDllName)
        {
            var file = OperatingSystem.IsWindows() && !unmanagedDllName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                ? unmanagedDllName + ".dll"
                : unmanagedDllName;
            resolved = CheckedPath(Path.Combine(_entryDirectory, file)) ??
                CheckedPath(Path.Combine(_entryDirectory, "runtimes", RuntimeInformation.RuntimeIdentifier, "native", file));
        }
        return resolved == null ? 0 : LoadUnmanagedDllFromPath(resolved);
    }

    private string? CheckedPath(string? path)
    {
        if (path == null || !File.Exists(path))
        {
            return null;
        }
        return PluginFiles.Resolve(_directory, Path.GetRelativePath(_directory, path));
    }
}
