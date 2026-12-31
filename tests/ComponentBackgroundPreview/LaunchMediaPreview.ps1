param(
    [ValidateSet('component-editors', 'features', 'property-editor', 'media', 'system-status', 'spectrum', 'scene-blobs', 'auto-preview', 'webview2', 'webview2-missing-runtime', 'acrylic-foreground', 'ruleset', 'clock-flash', 'countdown', 'shadow', 'opacity', 'stroke', 'scene-list-motion', 'scene-preview-card', 'parallax', 'transform3d', 'static-background', 'theme', 'theme-light-cold-start', 'toast', 'rendering', 'rendering-user')]
    [string]$Scenario = 'media'
)

$ErrorActionPreference = 'Stop'

# Activate only the isolated test package. This package has no lock-screen extension.
$project = if ($Scenario -in 'rendering', 'rendering-user') { 'RenderingPreview' } else { 'ComponentBackgroundPreview' }
$packageName = if ($Scenario -in 'rendering', 'rendering-user') { 'dev.hellowrc.OhMyLockScreen.RenderingPreview' } else { 'dev.hellowrc.OhMyLockScreen.BackgroundPreview' }
$previewLayout = Join-Path (Split-Path $PSScriptRoot) "$project\bin\x64\Debug\net10.0-windows10.0.26100.0\win-x64"
$previewManifest = Join-Path $previewLayout 'AppxManifest.xml'
if (-not (Test-Path -LiteralPath $previewManifest)) {
    throw "Build $project for Debug/x64 before launching it."
}

$previewPackage = Get-AppxPackage -Name $packageName
[xml]$layoutManifest = Get-Content -LiteralPath $previewManifest -Raw
$layoutVersion = [version]$layoutManifest.Package.Identity.Version
# Extension/capability changes use a higher package version; ordinary rebuilds reuse registration.
if (-not $previewPackage -or $previewPackage.InstallLocation -ne $previewLayout -or [version]$previewPackage.Version -lt $layoutVersion) {
    Add-AppxPackage -Register $previewManifest -ForceApplicationShutdown
    $previewPackage = Get-AppxPackage -Name $packageName
}

if (-not ('MediaPreviewActivation' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

public static class MediaPreviewActivation
{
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

$localState = Join-Path $env:LOCALAPPDATA "Packages\$($previewPackage.PackageFamilyName)\LocalState"
New-Item -ItemType Directory -Path $localState -Force | Out-Null
$lightFlag = Join-Path $localState 'force-light-theme.flag'
if ($Scenario -eq 'theme-light-cold-start') {
    Set-Content -LiteralPath $lightFlag -Value '1' -NoNewline
} elseif (Test-Path -LiteralPath $lightFlag) {
    Remove-Item -LiteralPath $lightFlag -Force
}

[MediaPreviewActivation]::Launch("$($previewPackage.PackageFamilyName)!App", $Scenario)
