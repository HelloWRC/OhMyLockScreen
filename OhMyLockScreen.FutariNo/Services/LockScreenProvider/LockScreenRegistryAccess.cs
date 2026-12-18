using Microsoft.Win32;
using OhMyLockScreen.Core.Models.LockScreenProvider;

namespace OhMyLockScreen.FutariNo.Services.LockScreenProvider;

internal readonly record struct LockScreenRegistryValue(object? Value, RegistryValueKind Kind = RegistryValueKind.String);

internal sealed record LockScreenRegistryState(bool IsEnabled, string? Value);

internal interface ILockScreenRegistryView
{
    LockScreenRegistryValue ReadValue(string keyPath, string valueName);
    void WriteValue(string keyPath, string valueName, LockScreenRegistryValue value);
}

internal sealed class LockScreenRegistryAccess(
    IReadOnlyList<ILockScreenRegistryView> views,
    string keyPath,
    string valueName)
{
    internal LockScreenRegistryState Read(string expectedValue)
    {
        string? firstValue = null;
        foreach (var view in views)
        {
            var value = view.ReadValue(keyPath, valueName).Value as string;
            firstValue ??= value;
            if (string.Equals(value, expectedValue, StringComparison.OrdinalIgnoreCase))
            {
                return new LockScreenRegistryState(true, value);
            }
        }

        return new LockScreenRegistryState(false, firstValue);
    }

    internal LockScreenRegistryState SetEnabled(string expectedValue, bool enabled)
    {
        var requested = new LockScreenRegistryValue(enabled ? expectedValue : LockScreenProviderProtocol.DefaultLockAppAumId);
        var previous = views.Select(view => view.ReadValue(keyPath, valueName)).ToArray();
        var targets = Enumerable.Range(0, views.Count)
            .Where(i => enabled || string.Equals(previous[i].Value as string, expectedValue, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        var attempted = new Stack<int>();
        try
        {
            foreach (var i in targets)
            {
                // The two registry views may share the same value.
                var current = views[i].ReadValue(keyPath, valueName);
                if (current == requested)
                {
                    continue;
                }

                if (!enabled && current != previous[i])
                {
                    throw new InvalidOperationException("锁屏提供方已在其他应用中更改。");
                }

                attempted.Push(i);
                views[i].WriteValue(keyPath, valueName, requested);
            }

            if (targets.Any(i => views[i].ReadValue(keyPath, valueName) != requested))
            {
                throw new InvalidOperationException("无法验证锁屏提供方设置。");
            }

            var state = Read(expectedValue);
            if (state.IsEnabled != enabled)
            {
                throw new InvalidOperationException("锁屏提供方已在其他应用中更改。");
            }

            return state;
        }
        catch (Exception exception)
        {
            var errors = new List<string>();
            foreach (var i in attempted)
            {
                try
                {
                    if (views[i].ReadValue(keyPath, valueName) == requested)
                    {
                        views[i].WriteValue(keyPath, valueName, previous[i]);
                    }
                }
                catch (Exception rollback)
                {
                    errors.Add(rollback.Message);
                }
            }

            if (errors.Count > 0)
            {
                throw new InvalidOperationException($"恢复原锁屏设置失败：{string.Join("；", errors)}", exception);
            }

            throw;
        }
    }
}
