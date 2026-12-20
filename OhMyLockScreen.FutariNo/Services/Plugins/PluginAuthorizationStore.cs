using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using OhMyLockScreen.Core.Plugins;

namespace OhMyLockScreen.FutariNo.Services.Plugins;

internal enum AuthorizationChoice
{
    Later,
    Allow,
    Deny
}

internal sealed record PluginAuthorization(string Digest, AuthorizationChoice Choice, long ApplicationStart);

internal sealed class PluginAuthorizationStore
{
    private readonly string _grants;

    internal PluginAuthorizationStore(string directory)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User ?? throw new UnauthorizedAccessException();
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None, AccessControlType.Allow));

        var root = new DirectoryInfo(directory);
        root.Create(security);
        PluginFiles.RejectLink(root.FullName);
        var actual = root.GetAccessControl();
        if (!actual.AreAccessRulesProtected ||
            actual.GetAccessRules(true, true, typeof(SecurityIdentifier)) is not [FileSystemAccessRule rule] ||
            !user.Equals(rule.IdentityReference) || rule.AccessControlType != AccessControlType.Allow ||
            rule.InheritanceFlags != (InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit))
        {
            throw new UnauthorizedAccessException("全信任插件目录的访问权限不安全。");
        }

        root.Attributes |= FileAttributes.Hidden;
        _grants = Directory.CreateDirectory(PluginFiles.Resolve(root.FullName, "Grants")).FullName;
        SnapshotRoot = Directory.CreateDirectory(PluginFiles.Resolve(root.FullName, "Snapshots")).FullName;
        ConfigRoot = PluginFiles.Resolve(root.FullName, "Config");
    }

    internal string SnapshotRoot { get; }
    internal string ConfigRoot { get; }

    private string RecordPath(string id)
    {
        if (!PluginManifest.IsValidId(id)) throw new InvalidDataException("插件 ID 无效。");
        return PluginFiles.Resolve(_grants, id + ".json");
    }

    internal PluginAuthorization? Read(string id)
    {
        var path = RecordPath(id);
        if (!File.Exists(path)) return null;
        try
        {
            using var file = File.OpenRead(path);
            var record = JsonSerializer.Deserialize<PluginAuthorization>(file);
            return record is { Digest.Length: 64, ApplicationStart: > 0 } ? record : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal void Save(string id, PluginAuthorization? record)
    {
        var path = RecordPath(id);
        if (record is null)
        {
            File.Delete(path);
            return;
        }

        var temp = Path.Combine(_grants, Guid.NewGuid().ToString("N"));
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(file, record);
                file.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            File.Delete(temp);
        }
    }
}
