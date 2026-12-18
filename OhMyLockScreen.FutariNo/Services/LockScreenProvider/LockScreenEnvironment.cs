using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security;
using System.Security.Principal;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace OhMyLockScreen.FutariNo.Services.LockScreenProvider;

internal static partial class LockScreenEnvironment
{
    private const string PoliciesSystemKeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System";

    [SupportedOSPlatform("windows")]
    internal static string? Check()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return Evaluate(
            ReadDword("EnableLUA") != 0,
            IsBuiltInAdministrator(identity.User),
            (ReadDword("FilterAdministratorToken") ?? 0) != 0,
            HasUnfilteredElevatedToken(identity.AccessToken));
    }

    internal static string? Evaluate(
        bool uacEnabled,
        bool isBuiltInAdministrator,
        bool filterAdministratorToken,
        bool hasUnfilteredElevatedToken)
    {
        var reasons = new List<string>(2);
        if (!uacEnabled)
        {
            reasons.Add("已禁用用户账户控制（UAC）");
        }

        if (isBuiltInAdministrator && !filterAdministratorToken)
        {
            reasons.Add("当前以未受 UAC 筛选的内置 Administrator 账户登录");
        }

        if (reasons.Count > 0)
        {
            return $"当前系统环境不支持设置第三方锁屏：{string.Join("，且", reasons)}。";
        }

        return hasUnfilteredElevatedToken
            ? "当前系统环境不支持设置第三方锁屏：当前登录会话仍未启用 UAC 令牌筛选，请重启系统后重试。"
            : null;
    }

    [SupportedOSPlatform("windows")]
    internal static bool IsBuiltInAdministrator(SecurityIdentifier? user) =>
        user?.AccountDomainSid is { } domainSid &&
        user == new SecurityIdentifier(WellKnownSidType.AccountAdministratorSid, domainSid);

    [SupportedOSPlatform("windows")]
    private static int? ReadDword(string valueName)
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = root.OpenSubKey(PoliciesSystemKeyPath);
            return key?.GetValue(valueName) is int value ? value : null;
        }
        catch (Exception exception) when (exception is SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    [SupportedOSPlatform("windows")]
    private static bool HasUnfilteredElevatedToken(SafeAccessTokenHandle token)
    {
        const int tokenElevationType = 18;
        const int tokenElevationTypeDefault = 1;
        const int tokenElevation = 20;
        return !token.IsInvalid && !token.IsClosed &&
            GetTokenInformation(token, tokenElevationType, out var type, sizeof(int), out _) != 0 &&
            type == tokenElevationTypeDefault &&
            GetTokenInformation(token, tokenElevation, out var elevated, sizeof(int), out _) != 0 &&
            elevated != 0;
    }

    [LibraryImport("advapi32.dll")]
    private static partial int GetTokenInformation(
        SafeAccessTokenHandle token, int informationClass, out int information, int size, out int returnLength);
}
