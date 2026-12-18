using Microsoft.Win32;

namespace OhMyLockScreen.FutariNo.Services.LockScreenProvider;

internal sealed class LockScreenRegistryView(RegistryView view) : ILockScreenRegistryView
{
    public LockScreenRegistryValue ReadValue(string keyPath, string valueName)
    {
        using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, view);
        using var key = baseKey.OpenSubKey(keyPath, writable: false);
        var value = key?.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        return value is null ? default : new(value, key!.GetValueKind(valueName));
    }

    public void WriteValue(string keyPath, string valueName, LockScreenRegistryValue value)
    {
        using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, view);
        if (value.Value is null)
        {
            using var existing = baseKey.OpenSubKey(keyPath, writable: true);
            existing?.DeleteValue(valueName, throwOnMissingValue: false);
            return;
        }

        using var key = baseKey.CreateSubKey(keyPath, writable: true);
        key.SetValue(valueName, value.Value, value.Kind);
    }
}
