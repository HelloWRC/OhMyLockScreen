param([switch]$ExcludeDesktopKey)

$ErrorActionPreference = 'Stop'
$bin = Join-Path $PSScriptRoot 'bin'
$layout = Join-Path $bin 'layout'
$assets = Join-Path $PSScriptRoot '..\..\OhMyLockScreen\Assets'
New-Item -ItemType Directory -Path $layout -Force | Out-Null
$manifest = Get-Content "$PSScriptRoot\AppxManifest.xml" -Raw
if ($ExcludeDesktopKey) {
    $manifest = $manifest.Replace('IgnorableNamespaces="uap uap5 rescap"', @'
xmlns:virtualization="http://schemas.microsoft.com/appx/manifest/virtualization/windows10"
         IgnorableNamespaces="uap uap5 rescap virtualization"
'@)
    $manifest = $manifest.Replace('</Properties>', @'
  <virtualization:RegistryWriteVirtualization>
      <virtualization:ExcludedKeys>
        <virtualization:ExcludedKey>HKEY_CURRENT_USER\Control Panel\Desktop</virtualization:ExcludedKey>
      </virtualization:ExcludedKeys>
    </virtualization:RegistryWriteVirtualization>
  </Properties>
'@)
    $manifest = $manifest.Replace('</Capabilities>', "  <rescap:Capability Name=""unvirtualizedResources"" />`n  </Capabilities>")
}
Set-Content "$layout\AppxManifest.xml" -Value $manifest -Encoding utf8
Copy-Item "$PSScriptRoot\Island.xaml" $layout
Copy-Item "$assets\StoreLogo.png" $layout
foreach ($size in '150x150', '44x44') {
    Copy-Item "$assets\Square$($size)Logo.scale-200.png" "$layout\Square$($size)Logo.png"
}

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$vs = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (!$vs) { throw 'Visual Studio x64 C++ tools are required.' }
$vcvars = Join-Path $vs 'VC\Auxiliary\Build\vcvars64.bat'
Push-Location $bin
try {
    $flags = 'cl.exe /nologo /W4 /std:c++20 /EHsc /MT /O2'
    $island = "$flags ..\Island.cpp user32.lib gdi32.lib windowsapp.lib /Fe:layout\Island.exe /link /SUBSYSTEM:WINDOWS /MANIFEST:EMBED /MANIFESTINPUT:..\..\..\OhMyLockScreen.Desktop\app.manifest"
    $launcher = "$flags ..\Probe.cpp user32.lib gdi32.lib advapi32.lib userenv.lib bcrypt.lib /Fe:layout\Probe.exe /link /SUBSYSTEM:WINDOWS"
    $compiler = "$island && $launcher"
    & cmd.exe /d /c ('call "{0}" && {1}' -f $vcvars, $compiler)
    if ($LASTEXITCODE) { throw "Compiler error $LASTEXITCODE" }
} finally {
    Pop-Location
}
