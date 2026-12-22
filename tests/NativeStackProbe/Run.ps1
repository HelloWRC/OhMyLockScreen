param(
    [switch]$CompareDesktop,
    [switch]$NativeDispatch,
    [switch]$FirstChance
)

$ErrorActionPreference = 'Stop'
$name = 'dev.hellowrc.OhMyLockScreen.NativeStackProbe'
$layout = Join-Path $PSScriptRoot 'bin\x64\Debug\net10.0-windows10.0.26100.0\win-x64'
$manifest = Join-Path $layout 'AppxManifest.xml'
if (-not (Test-Path -LiteralPath $manifest)) {
    throw 'Build NativeStackProbe for Debug/x64 first.'
}

$options = 'local'
if ($CompareDesktop) {
    if ([Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture -ne 'X64' -or $PSVersionTable.PSVersion -lt [version]'7.4') {
        throw 'Desktop comparison requires x64 PowerShell 7.4 or newer.'
    }
    $session = [guid]::NewGuid().ToString('N')
    $options = $session
    if (-not ('NativeStackProbe.StackInspector' -as [type])) {
        Add-Type -Path (Join-Path $PSScriptRoot 'StackInspector.cs') -CompilerOptions '/unsafe'
    }
}
if ($NativeDispatch) {
    $options += ' dispatch'
}
if ($FirstChance) {
    Push-Location $layout
    try {
        $flags = '/nologo', '/LD', '/std:c++20', '/EHsc', '/O2', '/MT', '/W4'
        $options += ' first-chance'
        & cl.exe @flags "$PSScriptRoot\FirstChance.cpp" runtimeobject.lib /link /APPCONTAINER
        if ($LASTEXITCODE -ne 0) {
            throw 'Failed to build the first-chance observer.'
        }
    } finally {
        Pop-Location
    }
}

$package = Get-AppxPackage -Name $name
if (-not $package) {
    Add-AppxPackage -Register $manifest
    $package = Get-AppxPackage -Name $name
}
if ($package.InstallLocation -ne $layout) {
    throw 'The probe is registered from another directory.'
}

if (-not ('NativeStackActivation' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

public static class NativeStackActivation
{
    [DllImport("kernel32.dll")]
    public static extern SafeProcessHandle OpenProcess(uint access, bool inherit, uint pid);

    [DllImport("kernel32.dll")]
    public static extern SafeWaitHandle OpenThread(uint access, bool inherit, uint tid);

    [DllImport("kernel32.dll")]
    public static extern uint GetProcessIdOfThread(SafeWaitHandle thread);

    [ComImport]
    [Guid("2E941141-7F97-4756-BA1D-9DECDE894A3D")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationActivationManager
    {
        [PreserveSig]
        int ActivateApplication(
            [MarshalAs(UnmanagedType.LPWStr)] string appUserModelId,
            [MarshalAs(UnmanagedType.LPWStr)] string arguments,
            uint options,
            out uint processId);
    }

    public static uint Launch(string appUserModelId, string scenario)
    {
        var type = Type.GetTypeFromCLSID(new Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C"));
        var manager = (IApplicationActivationManager)Activator.CreateInstance(type);
        try
        {
            uint processId;
            Marshal.ThrowExceptionForHR(manager.ActivateApplication(appUserModelId, scenario, 0, out processId));
            return processId;
        }
        finally
        {
            Marshal.ReleaseComObject(manager);
        }
    }
}
'@
}

$local = Join-Path $env:LOCALAPPDATA "Packages\$($package.PackageFamilyName)\LocalState"
$report = Join-Path $local 'probe.txt'
$started = [datetime]::UtcNow
$probeId = [NativeStackActivation]::Launch("$($package.PackageFamilyName)!App", $options)
if ($CompareDesktop) {
    $response = Join-Path $local $session
    $request = "$response.request"
    $process = [NativeStackActivation]::OpenProcess(0x410, $false, $probeId)
    try {
        $probe = Get-Process -Id $probeId
        if ($process.IsInvalid -or $probe.Path -ne (Join-Path $layout 'NativeStackProbe.exe')) {
            throw 'Cannot verify the activated probe.'
        }
        $timer = [Diagnostics.Stopwatch]::StartNew()
        while (-not $probe.HasExited -and $timer.Elapsed.TotalSeconds -lt 15) {
            if (-not [IO.File]::Exists($request)) {
                Start-Sleep -Milliseconds 5
                continue
            }
            $threadId = [uint32][IO.File]::ReadAllText($request)
            $thread = [NativeStackActivation]::OpenThread(0x40, $false, $threadId)
            try {
                if ($thread.IsInvalid -or [NativeStackActivation]::GetProcessIdOfThread($thread) -ne $probeId) {
                    throw 'The requested thread does not belong to the probe.'
                }
                $trace = [NativeStackProbe.StackInspector]::FromThread($process.DangerousGetHandle(), $thread.DangerousGetHandle())
                $summary = '0x{0:X8} frames={1}' -f $trace.Result, $trace.Frames.Length
                [IO.File]::WriteAllText("$response.tmp", $summary)
                [IO.File]::Delete($request)
                [IO.File]::Move("$response.tmp", $response)
            } finally {
                $thread.Dispose()
            }
        }
    } finally {
        $process.Dispose()
    }
} else {
    Wait-Process -Id $probeId -Timeout 15 -ErrorAction SilentlyContinue
}
if (-not (Test-Path -LiteralPath $report) -or (Get-Item $report).LastWriteTimeUtc -lt $started) {
    throw 'Probe produced no new report.'
}
$lines = Get-Content -LiteralPath $report
$lines
if (-not ($lines -match '^AppContainer=True ') -or
    -not ($lines -match '^Debug WinRT: COMException 0x80040201 managedStack=False source=winrt_origin frames=[1-9]') -or
    -not ($lines -match '^Debug XamlParse: XamlParseException 0x802B000A managedStack=False source=winrt_origin frames=[1-9]') -or
    -not ($lines -match '^\[Application.UnhandledException\] LayoutCycleException ') -or
    -not ($lines -match '^changes=') -or
    -not ($lines -match '^CsWinRT/IRestrictedErrorInfo: 0x00000000 frames=[1-9]') -or
    -not ($lines -match '^thread: rejected 0x80040201') -or
    ($lines -match 'ERROR:|expected failure missing|desktop timeout')) {
    throw 'Incomplete probe or failed control. Check probe.txt in the test package LocalState.'
}
if ($CompareDesktop) {
    $outside = @($lines -match '^desktop TEB ' -replace '^desktop ', '')
    $inside = @($lines -match '^TEB \(unverified\)')
    if ($outside.Count -ne @($lines -match '^\[').Count -or ($outside -join ',') -ne ($inside -join ',')) {
        throw 'Desktop and local thread inspection results differ.'
    }
}
if (-not ($lines -match '^Sentry winrt_origin frames=[1-9]')) {
    throw 'No projected origin stack was captured.'
}
if ($NativeDispatch -and -not ($lines -match '^Sentry xaml_dispatch frames=[1-9]')) {
    throw 'No native dispatch stack was captured.'
}
if ($FirstChance -and -not ($lines -match '^first chance \(candidate\).* frames=[1-9]')) {
    throw 'No first-chance stack was captured.'
}

$sources = @('winrt_origin')
if ($NativeDispatch) {
    $sources += 'xaml_dispatch'
}
foreach ($source in $sources) {
    $sample = Get-Item -LiteralPath (Join-Path $local "$source.json")
    $eventData = Get-Content -Raw -LiteralPath $sample.FullName | ConvertFrom-Json
    $frames = $eventData.exception.values[-1].stacktrace.frames
    $images = $eventData.debug_meta.images
    if ($sample.LastWriteTimeUtc -lt $started -or $eventData.tags.native_stack_source -ne $source -or
        -not $frames.Count -or -not $images.Count) {
        throw "Missing native stack or debug images for $source."
    }
    foreach ($frame in $frames) {
        $image = $images | Where-Object image_addr -eq $frame.image_addr
        if ($frame.platform -ne 'native' -or $image.type -ne 'pe' -or $image.code_file -ne $frame.package -or
            [uint64]$frame.instruction_addr -lt [uint64]$image.image_addr -or
            [uint64]$frame.instruction_addr -ge [uint64]$image.image_addr + $image.image_size) {
            throw "Invalid native frame for $source."
        }
    }
    $expected = if ($source -eq 'winrt_origin') { 'combase.dll' } else { 'Windows.UI.Xaml.dll' }
    $module = $images | Where-Object code_file -eq $expected
    if (-not $module.debug_id -or -not $module.code_id -or $module.debug_file -notlike '*.pdb') {
        throw "Missing symbol metadata for $expected."
    }
}
