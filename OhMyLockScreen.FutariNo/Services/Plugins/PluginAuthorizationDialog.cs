using System.Globalization;
using System.Runtime.InteropServices;
using OhMyLockScreen.Core.Plugins;
using OhMyLockScreen.FutariNo.Services.EditorWindow;

namespace OhMyLockScreen.FutariNo.Services.Plugins;

internal sealed partial class PluginAuthorizationDialog : IPluginAuthorizationDialog
{
    public bool IsDesktopUnlocked
    {
        get
        {
            const int sessionInfoEx = 25;
            if (WTSQuerySessionInformationW(0, -1, sessionInfoEx, out var data, out var size) == 0)
            {
                return false;
            }
            try
            {
                return size >= Marshal.SizeOf<SessionInfo>() &&
                    Marshal.PtrToStructure<SessionInfo>(data) is { Level: 1, State: 0, SessionFlags: 1 };
            }
            finally
            {
                WTSFreeMemory(data);
            }
        }
    }

    public async Task<AuthorizationChoice> AskAsync(PluginManifest manifest, CancellationToken token)
    {
        var result = await ShowAsync(
            $"{Identify(manifest)}\n\n允许后，此插件可以使用你的 Windows 帐户权限访问文件、运行程序并更改系统设置。请仅允许你信任的插件。\n\n选择仅适用于当前插件包。允许后需完整重启 OhMyLockScreen 才会加载。",
            "允许此插件使用系统集成权限吗？", ["允许", "拒绝", "稍后再说"], token);
        return result switch
        {
            0 => AuthorizationChoice.Allow,
            1 => AuthorizationChoice.Deny,
            _ => AuthorizationChoice.Later
        };
    }

    public async Task<bool> ConfirmResetAsync(PluginManifest manifest, bool allowed, CancellationToken token)
    {
        var action = allowed ? "撤销权限" : "清除拒绝记录";
        var note = allowed ? "已在运行的代码会在完整重启 OhMyLockScreen 后停止。\n" : "";
        return await ShowAsync(
            $"{Identify(manifest)}\n\n{note}只有插件再次申请使用系统集成权限时，才会重新询问你。",
            $"要{action}吗？", [action, "取消"], token) == 0;
    }

    private static string Identify(PluginManifest manifest)
    {
        var name = string.Concat(manifest.Name.Where(character =>
            char.GetUnicodeCategory(character) is not (UnicodeCategory.Format or
                UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)).Take(80));
        return $"插件 ID  {manifest.Id}\n版本  {Version.Parse(manifest.Version)}\n名称  {name}";
    }

    private async Task<int?> ShowAsync(string content, string title, string[] options, CancellationToken token)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token);
        var cancel = (uint)options.Length - 1;
        var dialog = EditorWindowRecovery.ShowMessageDialogAsync(content, title, options, cancel, cancel, linked.Token);
        // 等待选择时切到锁屏也要撤掉窗口，不能在解锁后继续询问。
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
        while (!dialog.IsCompleted)
        {
            var tick = timer.WaitForNextTickAsync().AsTask();
            if (await Task.WhenAny(dialog, tick) == dialog) break;
            if (!IsDesktopUnlocked)
            {
                linked.Cancel();
                await ((Task)dialog).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                throw new SessionLockedException();
            }
        }

        return await dialog;
    }

    // WTSINFOEXW 的 Data 联合体按其中的 LARGE_INTEGER 对齐。
    [StructLayout(LayoutKind.Explicit)]
    private struct SessionInfo
    {
        [FieldOffset(0)] public int Level;
        [FieldOffset(12)] public int State;
        [FieldOffset(16)] public int SessionFlags;
    }

    [LibraryImport("wtsapi32.dll")]
    private static partial int WTSQuerySessionInformationW(
        nint server, int session, int infoClass, out nint buffer, out int size);

    [LibraryImport("wtsapi32.dll")]
    private static partial void WTSFreeMemory(nint buffer);
}
