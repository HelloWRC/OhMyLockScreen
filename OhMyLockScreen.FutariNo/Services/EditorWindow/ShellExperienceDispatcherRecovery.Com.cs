using OhMyLockScreen.FutariNo.Abstractions.Services;
using OhMyLockScreen.FutariNo.Models;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using OhMyLockScreen.Services.Audio;

namespace OhMyLockScreen.FutariNo.Services.EditorWindow;

internal static partial class ShellExperienceDispatcherRecovery
{
    private const int RpcEChangedMode = unchecked((int)0x80010106);
    private const uint LocalServer = 4;

    private static readonly Guid ClsidImmersiveShell = new("C2F03A33-21F5-47FA-B4BB-156362A2F239");
    private static readonly Guid IidServiceProvider = new("6D5140C1-7436-11CE-8034-00AA006009FA");
    private static readonly Guid SidShellExperienceDispatcher = new("BE47F3F2-56C0-40DD-A5AD-BA88325EA0CE");
    private static readonly Guid IidShellExperienceDispatcher = new("69BB2711-C5F2-41DA-8D6D-448A336A24C5");
    private static readonly Guid IidShellExperienceDispatcherCustomization = new("B18447E2-209D-43D3-ADD5-A3434F4D558B");

    internal static ShellExperienceRecoveryResult TryRecover(string targetAppUserModelId)
    {
        if (string.IsNullOrWhiteSpace(targetAppUserModelId))
        {
            return new ShellExperienceRecoveryResult(false, EFail, false, false, [], "Target AUMID is empty.");
        }

        try
        {
            var probeExperienceId = $"UnlockRecoveryProbe_{Environment.ProcessId}";
            return RecoverWithCom(targetAppUserModelId, probeExperienceId);
        }
        catch (Exception exception)
        {
            return new ShellExperienceRecoveryResult(
                false,
                exception.HResult != 0 ? exception.HResult : EFail,
                false,
                false,
                [],
                exception.Message);
        }
    }

    private static ShellExperienceRecoveryResult RecoverWithCom(string targetAppUserModelId, string probeExperienceId)
    {
        var initHr = AudioInterop.CoInitializeEx(0, 0);
        var shouldUninitialize = initHr >= 0;
        if (!shouldUninitialize && initHr != RpcEChangedMode)
        {
            return new ShellExperienceRecoveryResult(false, initHr, false, false, [], "CoInitializeEx failed.");
        }

        try
        {
            var hr = CoCreateInstance(ClsidImmersiveShell, 0, LocalServer, IidServiceProvider, out var serviceProviderPointer);
            if (hr != 0)
            {
                return new ShellExperienceRecoveryResult(false, hr, false, false, [], "CoCreateInstance(CLSID_ImmersiveShell) failed.");
            }

            try
            {
                var serviceProvider = AudioInterop.WrapUnique<IServiceProvider>(serviceProviderPointer);
                try
                {
                    hr = serviceProvider.QueryService(SidShellExperienceDispatcher, IidShellExperienceDispatcher, out var dispatcherPointer);
                    if (hr != 0)
                    {
                        return new ShellExperienceRecoveryResult(false, hr, false, false, [], "QueryService(IShellExperienceDispatcher) failed.");
                    }

                    hr = serviceProvider.QueryService(
                        SidShellExperienceDispatcher,
                        IidShellExperienceDispatcherCustomization,
                        out var customizationPointer);
                    if (hr != 0)
                    {
                        Marshal.Release(dispatcherPointer);
                        return new ShellExperienceRecoveryResult(
                            false,
                            hr,
                            false,
                            false,
                            [],
                            "QueryService(IShellExperienceDispatcherCustomization) failed.");
                    }

                    using var session = new ComShellExperienceDispatcherSession(dispatcherPointer, customizationPointer);
                    return Recover(session, targetAppUserModelId, probeExperienceId);
                }
                finally
                {
                    AudioInterop.Release(serviceProvider);
                }
            }
            finally
            {
                Marshal.Release(serviceProviderPointer);
            }
        }
        finally
        {
            if (shouldUninitialize)
            {
                AudioInterop.CoUninitialize();
            }
        }
    }

    private sealed unsafe class ComShellExperienceDispatcherSession : IShellExperienceDispatcherSession
    {
        private readonly nint _dispatcherPointer;
        private readonly nint _customizationPointer;
        private readonly IShellExperienceDispatcher _dispatcher;
        private readonly IShellExperienceDispatcherCustomization _customization;
        private readonly ShellExperienceViewStateChangedHandlerStub _handlerStub = new();
        private void* _handlerPointer;

        internal ComShellExperienceDispatcherSession(nint dispatcherPointer, nint customizationPointer)
        {
            _dispatcherPointer = dispatcherPointer;
            _customizationPointer = customizationPointer;
            _dispatcher = AudioInterop.WrapUnique<IShellExperienceDispatcher>(dispatcherPointer);
            _customization = AudioInterop.WrapUnique<IShellExperienceDispatcherCustomization>(customizationPointer);
        }

        public int IsRegisteredApp(string appUserModelId, out bool isRegistered)
        {
            isRegistered = false;
            var hr = WindowsCreateString(appUserModelId, (uint)appUserModelId.Length, out var hAumid);
            if (hr != 0)
            {
                return hr;
            }

            try
            {
                hr = _dispatcher.IsRegisteredApp(hAumid, out var flag);
                isRegistered = hr == 0 && flag != 0;
                return hr;
            }
            finally
            {
                _ = WindowsDeleteString(hAumid);
            }
        }

        public int RegisterForShellExperienceViewEvents(string appUserModelId, string experienceId, out long token)
        {
            token = 0;
            var hr = WindowsCreateString(appUserModelId, (uint)appUserModelId.Length, out var hAumid);
            if (hr != 0)
            {
                return hr;
            }

            nint hExperienceId = 0;
            try
            {
                hr = WindowsCreateString(experienceId, (uint)experienceId.Length, out hExperienceId);
                if (hr != 0)
                {
                    return hr;
                }

                if (_handlerPointer is null)
                {
                    _handlerPointer = ComInterfaceMarshaller<IShellExperienceViewStateChangedHandler>.ConvertToUnmanaged(_handlerStub);
                }

                return _dispatcher.RegisterForShellExperienceViewEvents(
                    hAumid,
                    0,
                    hExperienceId,
                    0,
                    (nint)_handlerPointer,
                    out token);
            }
            finally
            {
                if (hExperienceId != 0)
                {
                    _ = WindowsDeleteString(hExperienceId);
                }

                _ = WindowsDeleteString(hAumid);
            }
        }

        public int UnregisterForShellExperienceViewEvents(long token) =>
            _dispatcher.UnregisterForShellExperienceViewEvents(token);

        public int SetDefaultHandlerForAppUserModelId(long token) =>
            _customization.SetDefaultHandlerForAppUserModelId(token);

        public void Dispose()
        {
            if (_handlerPointer is not null)
            {
                ComInterfaceMarshaller<IShellExperienceViewStateChangedHandler>.Free(_handlerPointer);
                _handlerPointer = null;
            }

            AudioInterop.Release(_customization);
            AudioInterop.Release(_dispatcher);
            Marshal.Release(_customizationPointer);
            Marshal.Release(_dispatcherPointer);
        }
    }

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(in Guid clsid, nint outer, uint context, in Guid iid, out nint instance);

    [LibraryImport("combase.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int WindowsCreateString(string sourceString, uint length, out nint hstring);

    [LibraryImport("combase.dll")]
    private static partial int WindowsDeleteString(nint hstring);
}

[GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
[Guid("6D5140C1-7436-11CE-8034-00AA006009FA")]
internal partial interface IServiceProvider
{
    [PreserveSig]
    int QueryService(in Guid guidService, in Guid riid, out nint ppvObject);
}

[GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
[Guid("69BB2711-C5F2-41DA-8D6D-448A336A24C5")]
internal partial interface IShellExperienceDispatcher
{
    [PreserveSig]
    int GetIids(out uint iidCount, out nint iids);

    [PreserveSig]
    int GetRuntimeClassName(out nint className);

    [PreserveSig]
    int GetTrustLevel(out int trustLevel);

    [PreserveSig]
    int RegisterForShellExperienceViewEvents(
        nint aumid,
        nint contract,
        nint experienceId,
        uint flags,
        nint handler,
        out long token);

    [PreserveSig]
    int UnregisterForShellExperienceViewEvents(long token);

    [PreserveSig]
    int IsRegisteredApp(nint aumid, out byte isRegistered);
}

[GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
[Guid("B18447E2-209D-43D3-ADD5-A3434F4D558B")]
internal partial interface IShellExperienceDispatcherCustomization
{
    [PreserveSig]
    int GetIids(out uint iidCount, out nint iids);

    [PreserveSig]
    int GetRuntimeClassName(out nint className);

    [PreserveSig]
    int GetTrustLevel(out int trustLevel);

    [PreserveSig]
    int SetDefaultHandlerForAppUserModelId(long token);
}

[GeneratedComInterface]
[Guid("6592B66A-4A51-5CCC-82C5-9042ACF93A44")]
internal partial interface IShellExperienceViewStateChangedHandler
{
    [PreserveSig]
    int Invoke(nint sender, nint args);
}

[GeneratedComClass]
internal sealed partial class ShellExperienceViewStateChangedHandlerStub : IShellExperienceViewStateChangedHandler, IAgileObject
{
    public int Invoke(nint sender, nint args) => 0;
}
