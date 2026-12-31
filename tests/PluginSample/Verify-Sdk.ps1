#requires -Version 7.0
param(
    [ValidateSet('Debug', 'Release')] [string] $Configuration = 'Release',
    [ValidateSet('x64', 'x86')] [string] $Platform = 'x64',
    [string] $Source,
    [string] $VersionSuffix,
    [string] $PackageOutputPath
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$workRoot = $env:RUNNER_TEMP ?? (Join-Path $root 'ci_tmp/bin/PluginSampleChecks')
$work = Join-Path $workRoot ([Guid]::NewGuid().ToString('N'))
$feed = Join-Path $work 'feed'
$project = Join-Path $work 'Week/Week.csproj'
$vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
$msbuild = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\Current\Bin\MSBuild.exe' |
    Select-Object -First 1
if (!$msbuild) { throw '找不到 Visual Studio MSBuild。' }

$common = @('/nologo', '/verbosity:minimal', "/p:Configuration=$Configuration", '/p:UseSharedCompilation=false')
if ($Source) { $common += "/p:RestoreSources=$Source" }

function Invoke-PluginBuild([string] $Path, [string[]] $Options) {
    & $msbuild $Path @common @Options
    if ($LASTEXITCODE -ne 0) { throw "构建失败。$Path" }
}

foreach ($name in 'OhMyLockScreen.PluginSdk.Core', 'OhMyLockScreen.PluginSdk') {
    Invoke-PluginBuild (Join-Path $root "$name/$name.csproj") @(
        '/restore', '/t:Pack', '/p:Platform=AnyCPU', "/p:PackageOutputPath=$feed", "/p:VersionSuffix=$VersionSuffix"
    )
}

$core = Get-ChildItem -LiteralPath $feed -Filter 'OhMyLockScreen.PluginSdk.Core.*.nupkg'
$version = $core.BaseName.Substring('OhMyLockScreen.PluginSdk.Core.'.Length)
$sdk = Join-Path $feed "OhMyLockScreen.PluginSdk.$version.nupkg"
if (!(Test-Path -LiteralPath $sdk)) {
    throw '两个 SDK 包的版本不一致。'
}
if ($VersionSuffix -and !$version.EndsWith("-$VersionSuffix")) {
    throw "SDK 包版本 $version 缺少预发布后缀 $VersionSuffix。"
}

foreach ($package in $core.FullName, $sdk) {
    $archive = [IO.Compression.ZipFile]::OpenRead($package)
    try {
        $spec = $archive.Entries | Where-Object FullName -Like '*.nuspec'
        $reader = [IO.StreamReader]::new($spec.Open())
        try {
            $metadata = ([xml]$reader.ReadToEnd()).package.metadata
        }
        finally {
            $reader.Dispose()
        }
        if ($metadata.license.type -ne 'expression' -or $metadata.license.InnerText -cne 'LGPL-3.0-only') {
            throw "SDK 包的许可证声明不正确。$package"
        }
        $generator = $archive.GetEntry('analyzers/dotnet/cs/OhMyLockScreen.Generators.dll')
        if (($generator.Length -gt 0) -ne ($package -eq $sdk)) {
            throw "只有 UWP SDK 应包含托管属性源生成器。$package"
        }
        $notices = 'LICENSE', 'COPYING.LESSER', 'LICENSING.md'
        if ($package -eq $sdk) {
            $notices += 'YamlDotNet.LICENSE.txt', 'osu-framework.txt'
        }
        foreach ($notice in $notices) {
            if (!$archive.GetEntry("licenses/$notice").Length) {
                throw "SDK 包缺少许可文件 licenses/$notice。$package"
            }
        }
    }
    finally {
        $archive.Dispose()
    }
}

# 使用独立副本检验增量编译，不改动示例工程和已安装插件。
foreach ($file in Get-ChildItem -LiteralPath $PSScriptRoot -Recurse -File) {
    $relative = [IO.Path]::GetRelativePath($PSScriptRoot, $file.FullName)
    if ($relative -match '(^|[\\/])(bin|obj)[\\/]' -or $file.Extension -eq '.ps1') { continue }
    $destination = Join-Path $work $relative
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $destination) | Out-Null
    Copy-Item -LiteralPath $file.FullName -Destination $destination
}

$tfm = 'net10.0-windows10.0.26100.0'
$bin = Join-Path $work "Week/bin/$Platform/$Configuration/$tfm"
$obj = Join-Path $work "Week/obj/$Platform/$Configuration/$tfm"
$manifest = Join-Path $work 'Week/manifest.yml'
$kit = (Get-ItemProperty 'HKLM:/SOFTWARE/Microsoft/Windows Kits/Installed Roots').KitsRoot10
$makepri = Join-Path $kit 'bin/10.0.26100.0/x64/makepri.exe'
$build = @(
    "/p:Platform=$Platform", "/p:OmlsSdkVersion=$version", "/p:RestoreAdditionalProjectSources=$feed",
    "/p:RestorePackagesPath=$work/packages"
)
if ($Source -and (Test-Path -LiteralPath $Source -PathType Container)) {
    $build += "/p:RestoreFallbackFolders=$Source"
}

function Test-PluginPackage([string] $Id) {
    $package = Join-Path $bin 'Week.omls-plugin'
    $zip = [IO.Compression.ZipFile]::OpenRead($package)
    try {
        $expected = 'Week.dll', 'Week.Contracts.dll', 'Week.FutariNo.dll', 'Humanizer.dll', 'Week.pri',
            'manifest.yml', 'README.md', 'icon.png'
        if (Compare-Object $expected $zip.Entries.FullName) {
            throw "插件包包含遗漏或多余的文件。$($zip.Entries.FullName -join ', ')"
        }
    }
    finally {
        $zip.Dispose()
    }

    $dump = Join-Path $work "$Id.xml"
    & $makepri dump /if (Join-Path $bin 'Week.pri') /of $dump /o | Out-Null
    if ($LASTEXITCODE -ne 0) { throw '无法读取示例 PRI。' }
    $xml = Get-Content -LiteralPath $dump -Raw
    if (!$xml.Contains("ms-resource://$Id/Files/Week/Themes/Generic.xbf")) {
        throw "资源映射未更新为 $Id。"
    }
    foreach ($page in 'WeekComponent', 'WeekEditorPanel', 'WeekProperties', 'BadgeOpacityEditor') {
        $generated = Get-Content -LiteralPath (Join-Path $obj "$page.g.i.cs") -Raw
        if (!$xml.Contains("ms-resource://$Id/Files/Week/$page.xbf") -or
            !$generated.Contains("ms-appx://$Id/Week/$page.xaml")) {
            throw "$page 资源映射未更新为 $Id。"
        }
    }
    $bindings = Get-Content -LiteralPath (Join-Path $obj 'WeekComponent.g.cs') -Raw
    if (!$bindings.Contains('BadgeOpacity')) {
        throw '示例组件未生成对托管属性 BadgeOpacity 的 XAML 绑定。'
    }
}

function Test-ManagedPropertyDiagnostics {
    $invalidSource = Join-Path $work 'Week/InvalidManagedProperties.cs'
    try {
        @'
using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Models;

[OhMyLockScreen.Shared.Abstractions.Services.Scripting.JsDriverType]
public class MissingDriverPartial
{
    public int Number { get; set; }
}

public class BaseReading
{
    public int Hour { get; set; }
}

[OhMyLockScreen.Shared.Abstractions.Services.Scripting.JsDriverType]
public partial class ConflictingReading : BaseReading
{
    public new int Hour { get; set; }
}

public partial class InvalidManagedProperties : ManagedObject
{
    [ManagedProperty]
    public double MissingPartial { get; set; }

    public const int ConflictProperty = 0;

    [ManagedProperty]
    public partial double Conflict { get; set; }

    [ManagedProperty(DefaultValue = "invalid")]
    public partial double WrongDefault { get; set; }

    [ManagedProperty(DefaultValue = new string[] { "x", "y" })]
    public partial string[] ArrayDefault { get; set; }
}
'@ | Set-Content -LiteralPath $invalidSource

        $PSNativeCommandUseErrorActionPreference = $false
        $output = & $msbuild $project @common @build /t:Compile 2>&1
        if ($LASTEXITCODE -eq 0) { throw '非法托管属性通过了编译。' }
        $expected = @{
            OMLS001 = 'MissingPartial'
            OMLS002 = 'Conflict'
            OMLS003 = 'WrongDefault'
            OMLS004 = 'MissingDriverPartial'
        }
        foreach ($code in $expected.Keys) {
            if (!($output -match "InvalidManagedProperties\.cs\(\d+,\d+\).*\b$code\b.*\b$($expected[$code])\b")) {
                throw "未检出托管属性诊断 $code。`n$($output -join [Environment]::NewLine)"
            }
        }
        if (!($output -match '\bOMLS003\b.*\bArrayDefault\b.*\bDefaultValueFactory\b')) {
            throw "数组默认值未提示改用 DefaultValueFactory。`n$($output -join [Environment]::NewLine)"
        }
        if (!($output -match '\bOMLS004\b.*\bConflictingReading\b')) {
            throw "未检出与继承成员冲突的 JS 成员。`n$($output -join [Environment]::NewLine)"
        }
        if ($output -match '\bCS8785\b|ValidManagedDefaults\.cs\(\d+,\d+\).*\bCS9248\b') {
            throw "非法默认值导致其他托管属性无法生成。`n$($output -join [Environment]::NewLine)"
        }
        Write-Output '已验证托管属性与 JS 驱动器诊断 OMLS001、OMLS002、OMLS003、OMLS004。'
    }
    finally {
        if (Test-Path -LiteralPath $invalidSource) {
            Remove-Item -LiteralPath $invalidSource
        }
    }
}

# 确认仅引用 SDK 的插件可使用原生 MCP 结果和 Microsoft.Extensions.AI 契约。
@'
using Microsoft.Extensions.AI;
using ModelContextProtocol.Protocol;
using OhMyLockScreen.Shared.Abstractions.Services.Mcp;

public sealed class ToolConsumer(IMcpToolService mcp, IAgentToolProvider agent)
{
    public ChatOptions CreateOptions() => new() { Tools = [.. agent.GetTools()] };

    public async Task<CallToolResult> GetVersionAsync(CancellationToken token) =>
        await mcp.CallToolAsync("get_app_version", cancellationToken: token);
}
'@ | Set-Content -LiteralPath (Join-Path $work 'Week/ToolConsumer.cs')

# 在临时插件内编译小数默认值和数组工厂，随后检查错误声明不会影响这个模型。
@'
using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Models;

public sealed partial class ValidManagedDefaults : ManagedObject
{
    [ManagedProperty(DefaultValue = 0.1f)]
    public partial float Fraction { get; set; }

    [ManagedProperty(DefaultValue = -0.12345679f)]
    public partial float? NullableFraction { get; set; }

    [ManagedProperty(DefaultValueFactory = nameof(CreateNames))]
    public partial string[] Names { get; set; }

    private static string[] CreateNames() => ["x", "y"];
}
'@ | Set-Content -LiteralPath (Join-Path $work 'Week/ValidManagedDefaults.cs')

Invoke-PluginBuild $project ($build + '/restore')
Test-PluginPackage 'dev.example.week'
(Get-Content -LiteralPath $manifest -Raw).Replace('dev.example.week', 'dev.example.updated') |
    Set-Content -LiteralPath $manifest
Invoke-PluginBuild $project $build
Test-PluginPackage 'dev.example.updated'
# 移除错误声明后再次增量构建，确保生成器和 XAML 编译能恢复。
Test-ManagedPropertyDiagnostics
(Get-Content -LiteralPath $manifest -Raw).Replace('dev.example.updated', 'dEv.Example.UpDated') |
    Set-Content -LiteralPath $manifest
Invoke-PluginBuild $project $build
Test-PluginPackage 'dEv.Example.UpDated'
if ($PackageOutputPath) {
    New-Item -ItemType Directory -Force -Path $PackageOutputPath | Out-Null
    Copy-Item -LiteralPath $core.FullName, $sdk -Destination $PackageOutputPath
}
Write-Output "插件 SDK 验证通过。$work"
