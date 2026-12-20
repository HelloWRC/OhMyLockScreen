using System.IO.Compression;
using Microsoft.Build.Framework;
using OhMyLockScreen.Core.Plugins;

namespace OhMyLockScreen.PluginSdk.Tasks;

public sealed class CreatePluginPackage : Microsoft.Build.Utilities.Task
{
    [Required]
    public string PackagePath { get; set; } = "";

    [Required]
    public ITaskItem[] Files { get; set; } = [];

    public string FutariNoAssembly { get; set; } = "";

    public override bool Execute()
    {
        try
        {
            var entries = CollectFiles();
            var output = Path.GetFullPath(PackagePath);
            Directory.CreateDirectory(Path.GetDirectoryName(output));
            var temp = output + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
                using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
                {
                    foreach (var entry in entries)
                    {
                        archive.CreateEntryFromFile(entry.Value, entry.Key);
                    }
                }

                if (File.Exists(output))
                {
                    File.Replace(temp, output, null);
                }
                else
                {
                    File.Move(temp, output);
                }
            }
            finally
            {
                File.Delete(temp);
            }

            Log.LogMessage(MessageImportance.High, $"插件包 -> {output}");
            return true;
        }
        catch (Exception exception)
        {
            Log.LogErrorFromException(exception);
            return false;
        }
    }

    private Dictionary<string, string> CollectFiles()
    {
        var entries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Files)
        {
            var source = file.GetMetadata("FullPath");
            var path = file.GetMetadata("PluginPath").Replace('\\', '/');
            if (path.Length == 0)
            {
                path = Path.GetFileName(source);
            }

            if (path.Contains(':') || path.Split('/').Any(part => part is "" or "." or ".."))
            {
                throw new InvalidDataException($"插件包路径无效。{path}");
            }

            if (file.GetMetadata("IsDependency") == "true" && IsHostAssembly(source))
            {
                continue;
            }

            if (entries.TryGetValue(path, out var previous))
            {
                // 两个入口通常会引用相同的契约程序集。内容不一致时禁止用其中一份覆盖另一份。
                if (!string.Equals(previous, source, StringComparison.OrdinalIgnoreCase)
                    && !File.ReadAllBytes(previous).SequenceEqual(File.ReadAllBytes(source)))
                {
                    throw new InvalidDataException($"插件包内的 {path} 来自不同内容的文件。{previous}，{source}");
                }

                continue;
            }
            entries.Add(path, source);
        }

        if (FutariNoAssembly.Length > 0 && !entries.ContainsKey(FutariNoAssembly.Replace('\\', '/')))
        {
            throw new InvalidDataException($"未收集到清单指定的 {FutariNoAssembly}，请检查 FutariNo 项目引用。");
        }

        return entries;
    }

    private static bool IsHostAssembly(string file)
    {
        var name = Path.GetFileNameWithoutExtension(file);
        const string suffix = ".resources";
        if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
        {
            name = name.Substring(0, name.Length - suffix.Length);
        }
        return PluginAssemblyPolicy.IsShared(name);
    }
}
