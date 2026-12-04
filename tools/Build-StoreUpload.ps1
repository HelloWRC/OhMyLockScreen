param(
    [ValidateSet('StoreOnly', 'SideloadOnly', 'StoreAndSideload')]
    [string]$BuildMode = 'StoreOnly',

    [string]$Platform = 'x64',

    [string]$Configuration = 'Release',

    [string]$PackageDirectory = '',

    [string]$CertificatePath = '',

    [string]$CertificatePassword = '',

    [switch]$GenerateTestArtifacts
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (-not (Test-Path -LiteralPath $vswhere)) {
    throw "vswhere.exe not found at '$vswhere'."
}

$msbuild = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
if ([string]::IsNullOrWhiteSpace($msbuild)) {
    throw 'Could not locate MSBuild.exe via vswhere.'
}

$repository = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repository 'OhMyLockScreen\OhMyLockScreen.csproj'

if ([string]::IsNullOrWhiteSpace($PackageDirectory)) {
    $defaultSubDir = if ($BuildMode -eq 'SideloadOnly') { 'artifacts\sideload' } else { 'artifacts\store' }
    $PackageDirectory = Join-Path $repository $defaultSubDir
}

New-Item -ItemType Directory -Path $PackageDirectory -Force | Out-Null
$normalizedPackageDir = $PackageDirectory.TrimEnd('\', '/') + '\'

$msbuildArgs = @(
    $project
    '-restore'
    '-target:_ValidateSigningCertificate;_GenerateAppxPackage'
    '-nologo'
    '-verbosity:minimal'
    "-p:Configuration=$Configuration"
    "-p:Platform=$Platform"
    "-p:UapAppxPackageBuildMode=$BuildMode"
    "-p:AppxPackageDir=$normalizedPackageDir"
)

if ($GenerateTestArtifacts) {
    $msbuildArgs += '-p:GenerateTestArtifacts=True'
}

if (-not [string]::IsNullOrWhiteSpace($CertificatePath)) {
    if (-not (Test-Path -LiteralPath $CertificatePath)) {
        throw "Signing certificate not found at '$CertificatePath'."
    }

    $resolvedCertPath = (Resolve-Path -LiteralPath $CertificatePath).Path
    $msbuildArgs += @(
        '-p:AppxPackageSigningEnabled=True'
        '-p:GenerateTemporaryStoreCertificate=False'
        "-p:PackageCertificateKeyFile=$resolvedCertPath"
    )

    if (-not [string]::IsNullOrEmpty($CertificatePassword)) {
        $msbuildArgs += "-p:PackageCertificatePassword=$CertificatePassword"
    }
}

& $msbuild @msbuildArgs
exit $LASTEXITCODE
