<#
.SYNOPSIS
    一键构建基于测试签名、且与发布包保持相同包身份的侧载测试包（MSIX）。

.DESCRIPTION
    从 OhMyLockScreen.Uwp/Package.appxmanifest（并与 Package.StoreAssociation.xml 交叉校验）读取发布包身份
    （Name 与 Publisher），在未指定 -CertificatePath 时自动在 artifacts/test-signing 下生成并复用与发布包
    Publisher 一致的无密码自签名测试证书，再复用 tools/Build-StoreUpload.ps1 以 SideloadOnly +
    GenerateTestArtifacts 模式输出完整的测试包目录（含 .msix、.cer 与 Dependencies）。

.EXAMPLE
    .\tools\Build-TestPackage.ps1

.EXAMPLE
    .\tools\Build-TestPackage.ps1 -Configuration Debug -Platform x64

.EXAMPLE
    .\tools\Build-TestPackage.ps1 -CertificatePath .\TestSigning.pfx
#>
param(
    [ValidateSet('x64', 'x86')]
    [string]$Platform = 'x64',

    [ValidateSet('Release', 'Debug')]
    [string]$Configuration = 'Release',

    [string]$PackageDirectory = '',

    [string]$CertificatePath = '',

    [string]$CertificatePassword = '',

    [switch]$RegenerateCertificate
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Add-Type -AssemblyName System.IO.Compression.FileSystem

function Get-ExpectedReleaseIdentity {
    param(
        [Parameter(Mandatory)]
        [string]$RepositoryRoot
    )

    $manifestPath = Join-Path $RepositoryRoot 'OhMyLockScreen.Uwp\Package.appxmanifest'
    if (-not (Test-Path -LiteralPath $manifestPath)) {
        throw "Package manifest not found at '$manifestPath'."
    }

    [xml]$manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding utf8
    $identityNode = $manifest.Package.Identity
    if ($null -eq $identityNode) {
        throw "Could not find <Identity> element in '$manifestPath'."
    }

    $name = [string]$identityNode.Name
    $publisher = [string]$identityNode.Publisher
    if ([string]::IsNullOrWhiteSpace($name) -or [string]::IsNullOrWhiteSpace($publisher)) {
        throw "Package manifest '$manifestPath' must declare non-empty Identity Name and Publisher."
    }

    $storeAssociationPath = Join-Path $RepositoryRoot 'OhMyLockScreen\Package.StoreAssociation.xml'
    if (Test-Path -LiteralPath $storeAssociationPath) {
        [xml]$storeAssociation = Get-Content -LiteralPath $storeAssociationPath -Raw -Encoding utf8
        $storePublisher = [string]$storeAssociation.StoreAssociation.Publisher
        $storeName = [string]$storeAssociation.StoreAssociation.ProductReservedInfo.MainPackageIdentityName

        if (-not [string]::IsNullOrWhiteSpace($storePublisher) -and $storePublisher -ne $publisher) {
            throw "Publisher mismatch between Package.appxmanifest ('$publisher') and Package.StoreAssociation.xml ('$storePublisher')."
        }

        if (-not [string]::IsNullOrWhiteSpace($storeName) -and $storeName -ne $name) {
            throw "Identity Name mismatch between Package.appxmanifest ('$name') and Package.StoreAssociation.xml ('$storeName')."
        }
    }

    return [pscustomobject]@{
        Name      = $name
        Publisher = $publisher
    }
}

function Test-SubjectMatchesPublisher {
    param(
        [Parameter(Mandatory)]
        [System.Security.Cryptography.X509Certificates.X509Certificate2]$Certificate,

        [Parameter(Mandatory)]
        [string]$ExpectedPublisher
    )

    if ($Certificate.Subject -ceq $ExpectedPublisher) {
        return $true
    }

    try {
        $expectedDn = [System.Security.Cryptography.X509Certificates.X500DistinguishedName]::new($ExpectedPublisher)
        return [System.Linq.Enumerable]::SequenceEqual($Certificate.SubjectName.RawData, $expectedDn.RawData)
    }
    catch {
        return $false
    }
}

function ConvertFrom-SecureStringToPlainText {
    param(
        [Parameter(Mandatory)]
        [System.Security.SecureString]$SecureString
    )

    $bstr = [System.Runtime.InteropServices.Marshal]::SecureStringToBSTR($SecureString)
    try {
        return [System.Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr)
    }
    finally {
        [System.Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr)
    }
}

function Load-PfxCertificate {
    param(
        [Parameter(Mandatory)]
        [string]$Path,

        [string]$Password = ''
    )

    $flags = [System.Security.Cryptography.X509Certificates.X509KeyStorageFlags]::Exportable
    return [System.Security.Cryptography.X509Certificates.X509Certificate2]::new($Path, $Password, $flags)
}

function Resolve-OrCreateSigningCertificate {
    param(
        [Parameter(Mandatory)]
        [string]$RepositoryRoot,

        [Parameter(Mandatory)]
        [string]$ExpectedPublisher,

        [string]$ExplicitCertificatePath = '',

        [string]$ExplicitCertificatePassword = '',

        [switch]$ForceRegenerate
    )

    if (-not [string]::IsNullOrWhiteSpace($ExplicitCertificatePath)) {
        if ($ForceRegenerate) {
            throw '-RegenerateCertificate cannot be used together with -CertificatePath.'
        }

        if (-not (Test-Path -LiteralPath $ExplicitCertificatePath)) {
            throw "Signing certificate not found at '$ExplicitCertificatePath'."
        }

        $resolvedPath = (Resolve-Path -LiteralPath $ExplicitCertificatePath).Path
        $effectivePassword = $ExplicitCertificatePassword
        $cert = $null

        try {
            $cert = Load-PfxCertificate -Path $resolvedPath -Password $effectivePassword
        }
        catch {
            if ([string]::IsNullOrEmpty($effectivePassword)) {
                if (-not [string]::IsNullOrEmpty($env:OHMYLOCKSCREEN_TEST_CERT_PASSWORD)) {
                    $effectivePassword = $env:OHMYLOCKSCREEN_TEST_CERT_PASSWORD
                }
                elseif ([Environment]::UserInteractive) {
                    $secureInput = Read-Host -Prompt "Enter password for '$resolvedPath'" -AsSecureString
                    $effectivePassword = ConvertFrom-SecureStringToPlainText -SecureString $secureInput
                }
                else {
                    throw "Certificate '$resolvedPath' requires a password. Provide -CertificatePassword or set OHMYLOCKSCREEN_TEST_CERT_PASSWORD."
                }

                $cert = Load-PfxCertificate -Path $resolvedPath -Password $effectivePassword
            }
            else {
                throw
            }
        }

        try {
            if (-not $cert.HasPrivateKey) {
                throw "Certificate '$resolvedPath' does not contain a private key."
            }

            if (-not (Test-SubjectMatchesPublisher -Certificate $cert -ExpectedPublisher $ExpectedPublisher)) {
                throw "Certificate subject '$($cert.Subject)' does not match release Publisher '$ExpectedPublisher'."
            }

            if ($cert.NotAfter -le (Get-Date)) {
                throw "Certificate '$resolvedPath' expired on $($cert.NotAfter.ToString('yyyy-MM-dd HH:mm:ss'))."
            }

            Write-Host "Using specified signing certificate: $resolvedPath (Thumbprint: $($cert.Thumbprint))"
            return [pscustomobject]@{
                Path       = $resolvedPath
                Password   = $effectivePassword
                Thumbprint = $cert.Thumbprint
                Subject    = $cert.Subject
            }
        }
        finally {
            $cert.Dispose()
        }
    }

    $certDir = Join-Path $RepositoryRoot 'artifacts\test-signing'
    $autoPfxPath = Join-Path $certDir 'OhMyLockScreen.TestSigning.pfx'
    $autoCerPath = Join-Path $certDir 'OhMyLockScreen.TestSigning.cer'

    if (-not $ForceRegenerate -and (Test-Path -LiteralPath $autoPfxPath)) {
        $existingCert = $null
        try {
            $existingCert = Load-PfxCertificate -Path $autoPfxPath -Password ''
            $isReusable = $existingCert.HasPrivateKey `
                -and (Test-SubjectMatchesPublisher -Certificate $existingCert -ExpectedPublisher $ExpectedPublisher) `
                -and ($existingCert.NotAfter -gt (Get-Date).AddDays(7))

            if ($isReusable) {
                if (-not (Test-Path -LiteralPath $autoCerPath)) {
                    $cerBytes = $existingCert.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Cert)
                    [System.IO.File]::WriteAllBytes($autoCerPath, $cerBytes)
                }

                Write-Host "Reusing local test signing certificate: $autoPfxPath (Thumbprint: $($existingCert.Thumbprint))"
                return [pscustomobject]@{
                    Path       = $autoPfxPath
                    Password   = ''
                    Thumbprint = $existingCert.Thumbprint
                    Subject    = $existingCert.Subject
                }
            }

            Write-Warning "Existing test certificate at '$autoPfxPath' is expired or does not match '$ExpectedPublisher'; regenerating."
        }
        catch {
            Write-Warning "Could not load existing test certificate at '$autoPfxPath' ($($_.Exception.Message)); regenerating."
        }
        finally {
            if ($null -ne $existingCert) {
                $existingCert.Dispose()
            }
        }
    }

    New-Item -ItemType Directory -Path $certDir -Force | Out-Null

    Write-Host "Generating self-signed test signing certificate for Publisher '$ExpectedPublisher'..."
    $newCert = New-SelfSignedCertificate `
        -Type Custom `
        -Subject $ExpectedPublisher `
        -KeyUsage DigitalSignature `
        -KeyAlgorithm RSA `
        -KeyLength 2048 `
        -HashAlgorithm SHA256 `
        -KeyExportPolicy Exportable `
        -FriendlyName 'OhMyLockScreen Test Signing' `
        -NotBefore (Get-Date).AddMinutes(-5) `
        -NotAfter (Get-Date).AddYears(5) `
        -CertStoreLocation 'Cert:\CurrentUser\My' `
        -TextExtension @(
            '2.5.29.37={text}1.3.6.1.5.5.7.3.3'
            '2.5.29.19={text}'
        )

    $thumbprint = $newCert.Thumbprint
    $subject = $newCert.Subject

    try {
        $pfxBytes = $newCert.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Pfx)
        $cerBytes = $newCert.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Cert)
        [System.IO.File]::WriteAllBytes($autoPfxPath, $pfxBytes)
        [System.IO.File]::WriteAllBytes($autoCerPath, $cerBytes)
    }
    finally {
        # Remove from Cert:\CurrentUser\My so repeated regenerations do not accumulate temporary store entries.
        Remove-Item -LiteralPath "Cert:\CurrentUser\My\$thumbprint" -Force -ErrorAction SilentlyContinue
        $newCert.Dispose()
    }

    Write-Host "Created test signing certificate: $autoPfxPath (Thumbprint: $thumbprint)"
    return [pscustomobject]@{
        Path       = $autoPfxPath
        Password   = ''
        Thumbprint = $thumbprint
        Subject    = $subject
    }
}

function Read-MsixIdentity {
    param(
        [Parameter(Mandatory)]
        [string]$MsixPath
    )

    $zip = [System.IO.Compression.ZipFile]::OpenRead($MsixPath)
    try {
        $entry = $zip.GetEntry('AppxManifest.xml')
        if ($null -eq $entry) {
            throw "AppxManifest.xml was not found inside '$MsixPath'."
        }

        $stream = $entry.Open()
        try {
            $reader = [System.IO.StreamReader]::new($stream)
            try {
                [xml]$manifest = $reader.ReadToEnd()
            }
            finally {
                $reader.Dispose()
            }
        }
        finally {
            $stream.Dispose()
        }

        $id = $manifest.Package.Identity
        return [pscustomobject]@{
            Name                  = [string]$id.Name
            Publisher             = [string]$id.Publisher
            Version               = [string]$id.Version
            ProcessorArchitecture = [string]$id.ProcessorArchitecture
        }
    }
    finally {
        $zip.Dispose()
    }
}

$repositoryRoot = Split-Path -Parent $PSScriptRoot
$buildStoreUploadScript = Join-Path $PSScriptRoot 'Build-StoreUpload.ps1'
if (-not (Test-Path -LiteralPath $buildStoreUploadScript)) {
    throw "Required build script not found at '$buildStoreUploadScript'."
}

if ([string]::IsNullOrWhiteSpace($PackageDirectory)) {
    $PackageDirectory = Join-Path $repositoryRoot 'artifacts\sideload'
}

$expectedIdentity = Get-ExpectedReleaseIdentity -RepositoryRoot $repositoryRoot
Write-Host "Target release package identity: Name=$($expectedIdentity.Name), Publisher=$($expectedIdentity.Publisher)"

$signingCert = Resolve-OrCreateSigningCertificate `
    -RepositoryRoot $repositoryRoot `
    -ExpectedPublisher $expectedIdentity.Publisher `
    -ExplicitCertificatePath $CertificatePath `
    -ExplicitCertificatePassword $CertificatePassword `
    -ForceRegenerate:$RegenerateCertificate

$buildStartTime = (Get-Date).AddSeconds(-2)

$buildParams = @{
    BuildMode             = 'SideloadOnly'
    Platform              = $Platform
    Configuration         = $Configuration
    PackageDirectory      = $PackageDirectory
    CertificatePath       = $signingCert.Path
    GenerateTestArtifacts = $true
}
if (-not [string]::IsNullOrEmpty($signingCert.Password)) {
    $buildParams.CertificatePassword = $signingCert.Password
}

Write-Host "Building sideload test package ($Configuration|$Platform) into '$PackageDirectory'..."
& $buildStoreUploadScript @buildParams
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}

$resolvedPackageDir = (Resolve-Path -LiteralPath $PackageDirectory).Path
$candidates = @(
    Get-ChildItem -LiteralPath $resolvedPackageDir -Filter '*.msix' -File -Recurse |
        Where-Object {
            $_.LastWriteTime -ge $buildStartTime -and
            $_.FullName -notmatch '\\Dependencies\\'
        } |
        Sort-Object LastWriteTime -Descending
)

if ($candidates.Count -eq 0) {
    throw "Build succeeded, but no newly generated .msix package was found under '$resolvedPackageDir'."
}

$msixFile = $candidates[0]
$actualIdentity = Read-MsixIdentity -MsixPath $msixFile.FullName

if ($actualIdentity.Name -ne $expectedIdentity.Name) {
    throw "Built MSIX Name '$($actualIdentity.Name)' does not match expected release Name '$($expectedIdentity.Name)'."
}

if ($actualIdentity.Publisher -ne $expectedIdentity.Publisher) {
    throw "Built MSIX Publisher '$($actualIdentity.Publisher)' does not match expected release Publisher '$($expectedIdentity.Publisher)'."
}

$signature = Get-AuthenticodeSignature -LiteralPath $msixFile.FullName
if ($null -eq $signature.SignerCertificate) {
    throw "Built MSIX '$($msixFile.FullName)' is not signed (Status: $($signature.Status))."
}

if ($signature.SignerCertificate.Thumbprint -ne $signingCert.Thumbprint) {
    throw "Built MSIX signer thumbprint '$($signature.SignerCertificate.Thumbprint)' does not match expected test certificate thumbprint '$($signingCert.Thumbprint)'."
}

$packageFolder = $msixFile.Directory.FullName
$cerFile = Join-Path $packageFolder ($msixFile.BaseName + '.cer')
if (-not (Test-Path -LiteralPath $cerFile)) {
    $fallbackCer = Get-ChildItem -LiteralPath $packageFolder -Filter '*.cer' -File | Select-Object -First 1
    $cerFile = if ($null -ne $fallbackCer) { $fallbackCer.FullName } else { '' }
}

$archDepDir = Join-Path $packageFolder "Dependencies\$($actualIdentity.ProcessorArchitecture)"
$dependencies = @()
if (Test-Path -LiteralPath $archDepDir) {
    $dependencies = @(Get-ChildItem -LiteralPath $archDepDir -File | Where-Object { $_.Extension -in '.appx', '.msix' })
}

Write-Host ''
Write-Host 'Test package built and verified successfully:'
Write-Host "  Package      : $($msixFile.FullName)"
Write-Host "  Certificate  : $(if ($cerFile) { $cerFile } else { '(not found alongside package)' })"
Write-Host "  Identity     : $($actualIdentity.Name) v$($actualIdentity.Version) ($($actualIdentity.ProcessorArchitecture))"
Write-Host "  Publisher    : $($actualIdentity.Publisher)"
Write-Host "  Thumbprint   : $($signature.SignerCertificate.Thumbprint)"
Write-Host "  Dependencies : $($dependencies.Count) file(s) in '$archDepDir'"
foreach ($dep in $dependencies) {
    Write-Host "    - $($dep.Name)"
}
