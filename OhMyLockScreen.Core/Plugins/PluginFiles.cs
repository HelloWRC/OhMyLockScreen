using System.Text.RegularExpressions;

namespace OhMyLockScreen.Core.Plugins;

public static partial class PluginFiles
{
    [GeneratedRegex(@"\A(?:con|aux|nul|prn|com[1-9¹²³]|lpt[1-9¹²³]) *(?:\.|\z)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DevicePattern();

    internal static bool IsDeviceName(string name) => DevicePattern().IsMatch(name);

    internal static void ValidateRelativePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 1024 ||
            path.IndexOfAny([':', '*', '?', '"', '<', '>', '|']) >= 0 || path.Any(char.IsControl) ||
            path.Split('/', '\\').Any(segment => segment.Length is 0 or > 255 ||
                segment.EndsWith('.') || segment.EndsWith(' ') || IsDeviceName(segment)))
        {
            throw new InvalidDataException("插件文件路径无效。");
        }
    }

    public static string Resolve(string directory, string relativePath)
    {
        ValidateRelativePath(relativePath);
        var current = Path.GetFullPath(directory);
        RejectLink(current);
        foreach (var segment in relativePath.Split('/', '\\'))
        {
            current = Path.Combine(current, segment);
            RejectLink(current);
        }

        return current;
    }

    internal static void RejectLink(string path)
    {
        try
        {
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            {
                throw new InvalidDataException("插件目录中不允许使用符号链接或联接。");
            }
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
    }
}
