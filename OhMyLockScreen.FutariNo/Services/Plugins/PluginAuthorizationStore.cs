using System.Runtime.Versioning;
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
        security.SetOwner(user);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None, AccessControlType.Allow));

        var root = new DirectoryInfo(directory);
        root.Create(security);
        PluginFiles.RejectLink(root.FullName);
        if (NeedsAccessRepair(root, user))
        {
            // 外部工具可能为沙箱添加读取权限。收回权限后重新核验，不能直接信任曾允许他人写入的记录。
            root.SetAccessControl(security);
            if (NeedsAccessRepair(root, user))
                throw new UnauthorizedAccessException("无法恢复全信任插件目录的访问权限。");
        }

        root.Attributes |= FileAttributes.Hidden;
        _grants = Directory.CreateDirectory(PluginFiles.Resolve(root.FullName, "Grants")).FullName;
        SnapshotRoot = Directory.CreateDirectory(PluginFiles.Resolve(root.FullName, "Snapshots")).FullName;
        ConfigRoot = PluginFiles.Resolve(root.FullName, "Config");
    }

    internal string SnapshotRoot { get; }
    internal string ConfigRoot { get; }

    [SupportedOSPlatform("windows")]
    private static bool NeedsAccessRepair(DirectoryInfo root, SecurityIdentifier user)
    {
        const FileSystemRights readOnly = FileSystemRights.ReadAndExecute | FileSystemRights.Synchronize;
        var actual = root.GetAccessControl();
        var descriptor = new RawSecurityDescriptor(actual.GetSecurityDescriptorBinaryForm(), 0);
        if (!actual.AreAccessRulesProtected || descriptor.DiscretionaryAcl is not { } acl ||
            descriptor.Owner != user)
        {
            throw new UnauthorizedAccessException("全信任插件目录的所有者或继承设置不安全。");
        }

        var hasUserRule = false;
        foreach (GenericAce entry in acl)
        {
            if (entry is not CommonAce { AceType: AceType.AccessAllowed, IsInherited: false } rule)
                throw new UnauthorizedAccessException("全信任插件目录包含意外的访问规则。");

            if (user.Equals(rule.SecurityIdentifier) && rule.AccessMask == (int)FileSystemRights.FullControl &&
                rule.AceFlags == (AceFlags.ContainerInherit | AceFlags.ObjectInherit))
            {
                hasUserRule = true;
            }
            else if ((rule.AccessMask & ~(int)readOnly) != 0)
            {
                throw new UnauthorizedAccessException("全信任插件目录的访问权限不安全。");
            }
        }

        if (!hasUserRule) throw new UnauthorizedAccessException("全信任插件目录缺少当前用户的访问权限。");
        return acl.Count > 1;
    }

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
