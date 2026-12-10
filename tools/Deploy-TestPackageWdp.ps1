<#
.SYNOPSIS
    通过 Windows Device Portal (WDP) REST API 将测试包（MSIX/APPX）部署到指定 Windows 设备。

.DESCRIPTION
    自动定位由 Build-TestPackage.ps1 生成的最新测试包（或使用 -PackagePath 指定的包/目录），
    自动匹配同目录的签名证书（.cer）和与包架构一致的依赖包（Dependencies\<arch>\*.appx|*.msix），
    支持有认证（Basic Auth）与无认证（-NoAuth 或省略凭据）两种 WDP 连接方式，自动获取并回传 CSRF-Token，
    通过 WDP 的 /api/app/packagemanager/package 接口以流式 multipart/form-data 上传，
    并轮询 /api/app/packagemanager/state 直至安装完成或返回详细失败原因。

.EXAMPLE
    .\tools\Deploy-TestPackageWdp.ps1 -Device 192.168.1.50 -NoAuth

.EXAMPLE
    .\tools\Deploy-TestPackageWdp.ps1 -Device 192.168.1.50 -Username dev

.EXAMPLE
    .\tools\Deploy-TestPackageWdp.ps1 -Device http://192.168.1.50:50080 -NoAuth -UninstallExisting

.EXAMPLE
    .\tools\Deploy-TestPackageWdp.ps1 -Device https://my-pc:50443 -PackagePath .\artifacts\sideload\OhMyLockScreen_0.2.5.0_x64_Test -Credential (Get-Credential)
#>
param(
    [Parameter(Mandatory)]
    [string]$Device,

    [int]$Port = 0,

    [switch]$UseHttp,

    [switch]$NoAuth,

    [string]$PackagePath = '',

    [string]$CertificatePath = '',

    [switch]$SkipCertificate,

    [string[]]$DependencyPaths = @(),

    [switch]$SkipDependencies,

    [PSCredential]$Credential,

    [string]$Username = '',

    [string]$Password = '',

    [switch]$VerifyTlsCertificate,

    [switch]$UninstallExisting,

    [int]$UploadTimeoutSeconds = 600,

    [int]$PollIntervalSeconds = 2,

    [int]$InstallTimeoutSeconds = 300
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Add-Type -AssemblyName System.IO.Compression.FileSystem
Add-Type -AssemblyName System.Net.Http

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

function Resolve-WdpBaseUri {
    param(
        [Parameter(Mandatory)]
        [string]$TargetDevice,

        [int]$OverridePort = 0,

        [switch]$PreferHttp
    )

    $trimmed = $TargetDevice.Trim()
    if ([string]::IsNullOrWhiteSpace($trimmed)) {
        throw 'Target -Device must not be empty.'
    }

    $hasScheme = $trimmed -match '^[a-zA-Z][a-zA-Z0-9+.-]*://'
    $rawUri = if ($hasScheme) {
        $trimmed
    }
    else {
        $scheme = if ($PreferHttp) { 'http' } else { 'https' }
        "${scheme}://${trimmed}"
    }

    $uri = $null
    if (-not [Uri]::TryCreate($rawUri, [UriKind]::Absolute, [ref]$uri)) {
        throw "Invalid -Device value '$TargetDevice'. Expected a host/IP or URL such as '192.168.1.50' or 'https://192.168.1.50:50443'."
    }

    if ($uri.Scheme -notin 'http', 'https') {
        throw "Unsupported scheme '$($uri.Scheme)' in -Device '$TargetDevice'. Only http and https are supported."
    }

    $builder = [UriBuilder]::new($uri)
    $builder.Path = ''
    $builder.Query = ''
    $builder.Fragment = ''

    # Detect whether the caller explicitly supplied a port (including :80 or :443).
    $authorityPart = ($rawUri -replace '^[a-zA-Z][a-zA-Z0-9+.-]*://', '').Split('/')[0]
    $hasExplicitPort = if ($authorityPart.StartsWith('[')) {
        $authorityPart -match '\]:\d+$'
    }
    else {
        $authorityPart -match ':\d+$'
    }

    if ($OverridePort -gt 0) {
        $builder.Port = $OverridePort
    }
    elseif (-not $hasExplicitPort) {
        # Windows Desktop Device Portal defaults: HTTPS 50443, HTTP 50080.
        $builder.Port = if ($builder.Scheme -eq 'http') { 50080 } else { 50443 }
    }

    return [Uri]$builder.Uri.GetLeftPart([UriPartial]::Authority)
}

function Read-PackageIdentity {
    param(
        [Parameter(Mandatory)]
        [string]$FilePath
    )

    $zip = [System.IO.Compression.ZipFile]::OpenRead($FilePath)
    try {
        $entry = $zip.GetEntry('AppxManifest.xml')
        $isBundle = $false
        if ($null -eq $entry) {
            $entry = $zip.GetEntry('AppxMetadata/AppxBundleManifest.xml')
            $isBundle = $true
        }

        if ($null -eq $entry) {
            return $null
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

        $id = if ($isBundle) { $manifest.Bundle.Identity } else { $manifest.Package.Identity }
        if ($null -eq $id) {
            return $null
        }

        $arch = if ($isBundle) { '' } else { [string]$id.ProcessorArchitecture }
        return [pscustomobject]@{
            Name                  = [string]$id.Name
            Publisher             = [string]$id.Publisher
            Version               = [string]$id.Version
            ProcessorArchitecture = $arch
            IsBundle              = $isBundle
        }
    }
    finally {
        $zip.Dispose()
    }
}

function Resolve-TestPackageArtifacts {
    param(
        [Parameter(Mandatory)]
        [string]$RepositoryRoot,

        [string]$InputPackagePath = '',

        [string]$InputCertificatePath = '',

        [switch]$NoCertificate,

        [string[]]$InputDependencyPaths = @(),

        [switch]$NoDependencies
    )

    $targetPath = if ([string]::IsNullOrWhiteSpace($InputPackagePath)) {
        Join-Path $RepositoryRoot 'artifacts\sideload'
    }
    else {
        $InputPackagePath
    }

    if (-not (Test-Path -LiteralPath $targetPath)) {
        throw "Package path not found: '$targetPath'. Run .\tools\Build-TestPackage.ps1 first or pass -PackagePath."
    }

    $resolvedTarget = (Resolve-Path -LiteralPath $targetPath).Path
    $packageExtensions = @('.msix', '.msixbundle', '.appx', '.appxbundle')

    if (Test-Path -LiteralPath $resolvedTarget -PathType Leaf) {
        $mainPackageFile = Get-Item -LiteralPath $resolvedTarget
        if ($mainPackageFile.Extension.ToLowerInvariant() -notin $packageExtensions) {
            throw "Unsupported package file '$($mainPackageFile.FullName)'. Expected one of: $($packageExtensions -join ', ')."
        }
    }
    else {
        $candidates = @(
            Get-ChildItem -LiteralPath $resolvedTarget -File -Recurse |
                Where-Object {
                    $_.Extension.ToLowerInvariant() -in $packageExtensions -and
                    $_.FullName -notmatch '\\Dependencies\\'
                } |
                Sort-Object LastWriteTimeUtc -Descending
        )

        if ($candidates.Count -eq 0) {
            throw "No MSIX/APPX package found under '$resolvedTarget'. Run .\tools\Build-TestPackage.ps1 first."
        }

        $mainPackageFile = $candidates[0]
    }

    $identity = Read-PackageIdentity -FilePath $mainPackageFile.FullName
    $packageDir = $mainPackageFile.Directory.FullName

    $resolvedCerPath = ''
    if (-not $NoCertificate) {
        if (-not [string]::IsNullOrWhiteSpace($InputCertificatePath)) {
            if (-not (Test-Path -LiteralPath $InputCertificatePath)) {
                throw "Certificate file not found at '$InputCertificatePath'."
            }
            $resolvedCerPath = (Resolve-Path -LiteralPath $InputCertificatePath).Path
        }
        else {
            $sameNameCer = Join-Path $packageDir ($mainPackageFile.BaseName + '.cer')
            if (Test-Path -LiteralPath $sameNameCer) {
                $resolvedCerPath = $sameNameCer
            }
            else {
                $anyCer = Get-ChildItem -LiteralPath $packageDir -Filter '*.cer' -File | Select-Object -First 1
                if ($null -ne $anyCer) {
                    $resolvedCerPath = $anyCer.FullName
                }
            }
        }
    }

    $resolvedDeps = [System.Collections.Generic.List[string]]::new()
    if (-not $NoDependencies) {
        if ($InputDependencyPaths.Count -gt 0) {
            foreach ($depPath in $InputDependencyPaths) {
                if (-not (Test-Path -LiteralPath $depPath)) {
                    throw "Dependency package not found at '$depPath'."
                }
                $resolvedDeps.Add((Resolve-Path -LiteralPath $depPath).Path)
            }
        }
        else {
            $arch = if ($null -ne $identity -and -not [string]::IsNullOrWhiteSpace($identity.ProcessorArchitecture)) {
                $identity.ProcessorArchitecture
            }
            elseif ($mainPackageFile.BaseName -match '_(x64|x86|arm64|arm)(_|$)') {
                $Matches[1]
            }
            else {
                ''
            }

            if (-not [string]::IsNullOrWhiteSpace($arch)) {
                $depDir = Join-Path $packageDir "Dependencies\$arch"
                if (Test-Path -LiteralPath $depDir) {
                    $depFiles = @(
                        Get-ChildItem -LiteralPath $depDir -File |
                            Where-Object { $_.Extension.ToLowerInvariant() -in '.appx', '.msix' } |
                            Sort-Object Name
                    )
                    foreach ($dep in $depFiles) {
                        $resolvedDeps.Add($dep.FullName)
                    }
                }
            }
        }
    }

    return [pscustomobject]@{
        MainPackagePath = $mainPackageFile.FullName
        MainPackageName = $mainPackageFile.Name
        CertificatePath = $resolvedCerPath
        DependencyPaths = @($resolvedDeps)
        Identity        = $identity
    }
}

function Resolve-BasicAuthHeaderValue {
    param(
        [switch]$DisableAuth,

        [PSCredential]$InputCredential,

        [string]$InputUsername = '',

        [string]$InputPassword = ''
    )

    $hasCredentials = ($null -ne $InputCredential) `
        -or (-not [string]::IsNullOrWhiteSpace($InputUsername)) `
        -or (-not [string]::IsNullOrEmpty($InputPassword))

    if ($DisableAuth) {
        if ($hasCredentials) {
            throw '-NoAuth cannot be used together with -Credential, -Username, or -Password.'
        }

        return [pscustomobject]@{
            Header      = $null
            Description = 'None (NoAuth)'
            IsAnonymous = $true
        }
    }

    $user = ''
    $pass = ''

    if ($null -ne $InputCredential) {
        $user = $InputCredential.UserName
        $pass = $InputCredential.GetNetworkCredential().Password
    }
    elseif (-not [string]::IsNullOrWhiteSpace($InputUsername)) {
        $user = $InputUsername
        $pass = $InputPassword
        if ([string]::IsNullOrEmpty($pass)) {
            if (-not [string]::IsNullOrEmpty($env:WDP_PASSWORD)) {
                $pass = $env:WDP_PASSWORD
            }
            elseif ([Environment]::UserInteractive) {
                $securePass = Read-Host -Prompt "Enter WDP password for '$user'" -AsSecureString
                $pass = ConvertFrom-SecureStringToPlainText -SecureString $securePass
            }
            else {
                throw "WDP password is required for username '$user'. Provide -Password, -Credential, or set WDP_PASSWORD."
            }
        }
    }
    elseif (-not [string]::IsNullOrEmpty($InputPassword)) {
        throw '-Password was provided without -Username. Specify -Username or use -NoAuth for unauthenticated WDP.'
    }
    else {
        return [pscustomobject]@{
            Header      = $null
            Description = 'None (anonymous)'
            IsAnonymous = $true
        }
    }

    $bytes = [System.Text.Encoding]::UTF8.GetBytes("${user}:${pass}")
    return [pscustomobject]@{
        Header      = [System.Net.Http.Headers.AuthenticationHeaderValue]::new('Basic', [Convert]::ToBase64String($bytes))
        Description = "Basic ($user)"
        IsAnonymous = $false
    }
}

function Get-CsrfToken {
    param(
        [Parameter(Mandatory)]
        [System.Net.CookieContainer]$CookieContainer,

        [Parameter(Mandatory)]
        [Uri]$BaseUri,

        [System.Net.Http.HttpResponseMessage]$Response = $null
    )

    foreach ($cookie in $CookieContainer.GetCookies($BaseUri)) {
        if ($cookie.Name -ieq 'CSRF-Token' -and -not [string]::IsNullOrWhiteSpace($cookie.Value)) {
            return $cookie.Value
        }
    }

    # Fallback: parse Set-Cookie directly in case WDP set CSRF-Token with attributes (e.g. Secure over HTTP)
    # that CookieContainer filtered out, and ensure CookieContainer echoes it back alongside X-CSRF-Token.
    if ($null -ne $Response) {
        $setCookieValues = $null
        if ($Response.Headers.TryGetValues('Set-Cookie', [ref]$setCookieValues)) {
            foreach ($headerValue in $setCookieValues) {
                if ($headerValue -match '(?i)(?:^|;\s*)CSRF-Token=([^;\s]+)') {
                    $token = $Matches[1]
                    $CookieContainer.Add($BaseUri, [System.Net.Cookie]::new('CSRF-Token', $token, '/'))
                    return $token
                }
            }
        }
    }

    return ''
}

function Format-HResultCode {
    param(
        [Parameter(Mandatory)]
        [object]$Code
    )

    try {
        $intCode = [int]$Code
        $uintCode = [BitConverter]::ToUInt32([BitConverter]::GetBytes($intCode), 0)
        return ('{0} (0x{1:X8})' -f $intCode, $uintCode)
    }
    catch {
        return [string]$Code
    }
}

function Send-WdpRequest {
    param(
        [Parameter(Mandatory)]
        [System.Net.Http.HttpClient]$Client,

        [Parameter(Mandatory)]
        [System.Net.Http.HttpMethod]$Method,

        [Parameter(Mandatory)]
        [Uri]$Uri,

        [string]$CsrfToken = '',

        [System.Net.Http.HttpContent]$Content = $null
    )

    $request = [System.Net.Http.HttpRequestMessage]::new($Method, $Uri)
    try {
        if (-not [string]::IsNullOrWhiteSpace($CsrfToken)) {
            $request.Headers.Add('X-CSRF-Token', $CsrfToken)
        }
        if ($null -ne $Content) {
            $request.Content = $Content
        }

        return $Client.SendAsync($request).GetAwaiter().GetResult()
    }
    finally {
        # Caller owns $Content disposal when streaming files; detach before disposing request if needed.
        $request.Content = $null
        $request.Dispose()
    }
}

$repositoryRoot = Split-Path -Parent $PSScriptRoot
$authInfo = Resolve-BasicAuthHeaderValue -DisableAuth:$NoAuth -InputCredential $Credential -InputUsername $Username -InputPassword $Password
# When -NoAuth is set without an explicit scheme in -Device, default to HTTP (50080) unless -VerifyTlsCertificate requires HTTPS.
$preferHttp = $UseHttp -or ($NoAuth -and -not $VerifyTlsCertificate)
$baseUri = Resolve-WdpBaseUri -TargetDevice $Device -OverridePort $Port -PreferHttp:$preferHttp
$artifacts = Resolve-TestPackageArtifacts `
    -RepositoryRoot $repositoryRoot `
    -InputPackagePath $PackagePath `
    -InputCertificatePath $CertificatePath `
    -NoCertificate:$SkipCertificate `
    -InputDependencyPaths $DependencyPaths `
    -NoDependencies:$SkipDependencies

Write-Host "Target WDP Endpoint : $baseUri"
Write-Host "Authentication      : $($authInfo.Description)"
Write-Host "Package             : $($artifacts.MainPackagePath)"
if ($null -ne $artifacts.Identity) {
    Write-Host "Identity            : $($artifacts.Identity.Name) v$($artifacts.Identity.Version) ($($artifacts.Identity.ProcessorArchitecture))"
    Write-Host "Publisher           : $($artifacts.Identity.Publisher)"
}
if (-not [string]::IsNullOrWhiteSpace($artifacts.CertificatePath)) {
    Write-Host "Certificate         : $($artifacts.CertificatePath)"
}
elseif (-not $SkipCertificate) {
    Write-Warning 'No .cer certificate found alongside the package. Windows Desktop WDP requires the signing .cer unless the certificate is already trusted on the target device.'
}
Write-Host "Dependencies        : $($artifacts.DependencyPaths.Count) file(s)"
foreach ($dep in $artifacts.DependencyPaths) {
    Write-Host "  - $(Split-Path -Leaf $dep)"
}

$cookieContainer = [System.Net.CookieContainer]::new()
$handler = [System.Net.Http.HttpClientHandler]::new()
$handler.UseCookies = $true
$handler.CookieContainer = $cookieContainer
if (-not $VerifyTlsCertificate) {
    $handler.ServerCertificateCustomValidationCallback = [System.Net.Http.HttpClientHandler]::DangerousAcceptAnyServerCertificateValidator
}

$client = [System.Net.Http.HttpClient]::new($handler)
$client.Timeout = [TimeSpan]::FromSeconds($UploadTimeoutSeconds)
if ($null -ne $authInfo.Header) {
    $client.DefaultRequestHeaders.Authorization = $authInfo.Header
}

try {
    # 1. Handshake with /api/os/info to verify connectivity, auth, and acquire the CSRF-Token cookie.
    $osInfoUri = [Uri]::new($baseUri, '/api/os/info')
    Write-Host ''
    Write-Host "Connecting to Windows Device Portal ($osInfoUri)..."
    $csrfToken = ''
    $osInfoResponse = Send-WdpRequest -Client $client -Method ([System.Net.Http.HttpMethod]::Get) -Uri $osInfoUri
    try {
        $osInfoBody = $osInfoResponse.Content.ReadAsStringAsync().GetAwaiter().GetResult()
        if ($osInfoResponse.StatusCode -eq [System.Net.HttpStatusCode]::Unauthorized) {
            if ($authInfo.IsAnonymous) {
                throw 'WDP returned 401 Unauthorized (authentication is enabled on the target device). Remove -NoAuth and pass -Credential or -Username / -Password.'
            }
            throw 'WDP returned 401 Unauthorized. Verify the supplied -Credential or -Username / -Password.'
        }
        if (-not $osInfoResponse.IsSuccessStatusCode) {
            throw "Failed to connect to WDP ($osInfoUri): HTTP $([int]$osInfoResponse.StatusCode) $($osInfoResponse.ReasonPhrase). $osInfoBody"
        }

        $csrfToken = Get-CsrfToken -CookieContainer $cookieContainer -BaseUri $baseUri -Response $osInfoResponse

        if (-not [string]::IsNullOrWhiteSpace($osInfoBody)) {
            try {
                $osInfo = $osInfoBody | ConvertFrom-Json
                $computerName = if ($null -ne $osInfo.PSObject.Properties['ComputerName']) { $osInfo.ComputerName } else { '' }
                $osEdition = if ($null -ne $osInfo.PSObject.Properties['OsEdition']) { $osInfo.OsEdition } else { '' }
                $osVersion = if ($null -ne $osInfo.PSObject.Properties['OsVersion']) { $osInfo.OsVersion } else { '' }
                Write-Host "Connected: $computerName ($osEdition $osVersion)"
            }
            catch {
                Write-Host 'Connected to Windows Device Portal.'
            }
        }
    }
    finally {
        $osInfoResponse.Dispose()
    }

    # On some WDP builds (especially with authentication disabled), CSRF-Token is only issued on GET / rather than /api/os/info.
    if ([string]::IsNullOrWhiteSpace($csrfToken)) {
        $rootUri = [Uri]::new($baseUri, '/')
        $rootResponse = Send-WdpRequest -Client $client -Method ([System.Net.Http.HttpMethod]::Get) -Uri $rootUri
        try {
            if ($rootResponse.IsSuccessStatusCode) {
                $csrfToken = Get-CsrfToken -CookieContainer $cookieContainer -BaseUri $baseUri -Response $rootResponse
            }
        }
        finally {
            $rootResponse.Dispose()
        }
    }

    # 2. Optionally uninstall existing package(s) matching the same Identity Name before sideloading.
    if ($UninstallExisting) {
        if ($null -eq $artifacts.Identity -or [string]::IsNullOrWhiteSpace($artifacts.Identity.Name)) {
            throw '-UninstallExisting requires reading Identity Name from the package manifest.'
        }

        $packagesUri = [Uri]::new($baseUri, '/api/app/packagemanager/packages')
        Write-Host "Querying installed packages matching '$($artifacts.Identity.Name)'..."
        $packagesResponse = Send-WdpRequest -Client $client -Method ([System.Net.Http.HttpMethod]::Get) -Uri $packagesUri
        try {
            $packagesBody = $packagesResponse.Content.ReadAsStringAsync().GetAwaiter().GetResult()
            if (-not $packagesResponse.IsSuccessStatusCode) {
                throw "Failed to list installed packages: HTTP $([int]$packagesResponse.StatusCode) $($packagesResponse.ReasonPhrase). $packagesBody"
            }

            $packagesData = $packagesBody | ConvertFrom-Json
            $installed = if ($null -ne $packagesData.PSObject.Properties['InstalledPackages']) { @($packagesData.InstalledPackages) } else { @() }
            $prefix = "$($artifacts.Identity.Name)_"
            $matches = @(
                $installed | Where-Object {
                    ($null -ne $_.PSObject.Properties['PackageFullName'] -and ([string]$_.PackageFullName).StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) -or
                    ($null -ne $_.PSObject.Properties['PackageFamilyName'] -and ([string]$_.PackageFamilyName).StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase))
                }
            )

            if ($matches.Count -eq 0) {
                Write-Host "No existing installation found for '$($artifacts.Identity.Name)'."
            }
            else {
                foreach ($pkg in $matches) {
                    $fullName = [string]$pkg.PackageFullName
                    if ([string]::IsNullOrWhiteSpace($fullName)) {
                        continue
                    }

                    Write-Host "Uninstalling existing package: $fullName ..."
                    $deleteUri = [Uri]::new($baseUri, "/api/app/packagemanager/package?package=$([Uri]::EscapeDataString($fullName))")
                    $deleteResponse = Send-WdpRequest -Client $client -Method ([System.Net.Http.HttpMethod]::Delete) -Uri $deleteUri -CsrfToken $csrfToken
                    try {
                        $deleteBody = $deleteResponse.Content.ReadAsStringAsync().GetAwaiter().GetResult()
                        if (-not $deleteResponse.IsSuccessStatusCode) {
                            throw "Failed to uninstall '$fullName': HTTP $([int]$deleteResponse.StatusCode) $($deleteResponse.ReasonPhrase). $deleteBody"
                        }
                        Write-Host "Uninstalled '$fullName'."
                    }
                    finally {
                        $deleteResponse.Dispose()
                    }
                }
            }
        }
        finally {
            $packagesResponse.Dispose()
        }
    }

    # 3. Stream main package, architecture-matched dependencies, and .cer via multipart/form-data.
    $filesToUpload = [System.Collections.Generic.List[string]]::new()
    $filesToUpload.Add($artifacts.MainPackagePath)
    foreach ($dep in $artifacts.DependencyPaths) {
        $filesToUpload.Add($dep)
    }
    if (-not [string]::IsNullOrWhiteSpace($artifacts.CertificatePath)) {
        $filesToUpload.Add($artifacts.CertificatePath)
    }

    $totalBytes = [int64]0
    foreach ($f in $filesToUpload) {
        $totalBytes += (Get-Item -LiteralPath $f).Length
    }
    $totalSizeMb = [math]::Round($totalBytes / 1MB, 2)

    $installUri = [Uri]::new($baseUri, "/api/app/packagemanager/package?package=$([Uri]::EscapeDataString($artifacts.MainPackageName))")
    Write-Host "Uploading $($filesToUpload.Count) file(s) ($totalSizeMb MB) to $installUri ..."

    $openStreams = [System.Collections.Generic.List[System.IO.Stream]]::new()
    $boundary = 'OhMyLockScreenWdpBoundary' + [Guid]::NewGuid().ToString('N')
    $multipart = [System.Net.Http.MultipartFormDataContent]::new($boundary)
    # Windows Device Portal's multipart parser expects an unquoted boundary token in Content-Type.
    $multipart.Headers.Remove('Content-Type') | Out-Null
    $multipart.Headers.TryAddWithoutValidation('Content-Type', "multipart/form-data; boundary=$boundary") | Out-Null
    try {
        foreach ($filePath in $filesToUpload) {
            $fileName = [System.IO.Path]::GetFileName($filePath)
            $fileStream = [System.IO.File]::Open($filePath, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::Read)
            $openStreams.Add($fileStream)

            $streamContent = [System.Net.Http.StreamContent]::new($fileStream)
            $streamContent.Headers.ContentType = [System.Net.Http.Headers.MediaTypeHeaderValue]::new('application/octet-stream')
            # Explicitly set standard ASCII Content-Disposition without RFC 5987 filename* parameters for WDP compatibility.
            $disposition = [System.Net.Http.Headers.ContentDispositionHeaderValue]::new('form-data')
            $disposition.Name = "`"$fileName`""
            $disposition.FileName = "`"$fileName`""
            $streamContent.Headers.ContentDisposition = $disposition

            $multipart.Add($streamContent)
        }

        $uploadStopwatch = [System.Diagnostics.Stopwatch]::StartNew()
        $uploadResponse = Send-WdpRequest -Client $client -Method ([System.Net.Http.HttpMethod]::Post) -Uri $installUri -CsrfToken $csrfToken -Content $multipart
        $uploadStopwatch.Stop()
        try {
            $uploadBody = $uploadResponse.Content.ReadAsStringAsync().GetAwaiter().GetResult()
            if (-not $uploadResponse.IsSuccessStatusCode) {
                throw "WDP rejected package upload: HTTP $([int]$uploadResponse.StatusCode) $($uploadResponse.ReasonPhrase). $uploadBody"
            }

            Write-Host ("Upload accepted in {0:N1}s. Waiting for installation to complete..." -f $uploadStopwatch.Elapsed.TotalSeconds)
        }
        finally {
            $uploadResponse.Dispose()
        }
    }
    finally {
        $multipart.Dispose()
        foreach ($s in $openStreams) {
            $s.Dispose()
        }
    }

    # 4. Poll /api/app/packagemanager/state until installation succeeds, fails, or times out.
    $stateUri = [Uri]::new($baseUri, '/api/app/packagemanager/state')
    $pollStopwatch = [System.Diagnostics.Stopwatch]::StartNew()
    $notFoundRetries = 0

    while ($pollStopwatch.Elapsed.TotalSeconds -lt $InstallTimeoutSeconds) {
        $stateResponse = Send-WdpRequest -Client $client -Method ([System.Net.Http.HttpMethod]::Get) -Uri $stateUri
        try {
            $statusCode = [int]$stateResponse.StatusCode
            $stateBody = $stateResponse.Content.ReadAsStringAsync().GetAwaiter().GetResult()

            if ($statusCode -eq 204) {
                Write-Host ("  Installing... ({0:N0}s elapsed)" -f $pollStopwatch.Elapsed.TotalSeconds)
                Start-Sleep -Seconds $PollIntervalSeconds
                continue
            }

            if ($statusCode -eq 404 -and $notFoundRetries -lt 5) {
                $notFoundRetries++
                Start-Sleep -Seconds $PollIntervalSeconds
                continue
            }

            if ($statusCode -ne 200) {
                throw "Unexpected response while polling installation state: HTTP $statusCode $($stateResponse.ReasonPhrase). $stateBody"
            }

            $state = $stateBody | ConvertFrom-Json
            $succeeded = ($null -ne $state.PSObject.Properties['Success'] -and [bool]$state.Success)
            if ($succeeded) {
                Write-Host ("Deployment succeeded in {0:N1}s!" -f $pollStopwatch.Elapsed.TotalSeconds)
                exit 0
            }

            $codeDisplay = if ($null -ne $state.PSObject.Properties['Code']) { Format-HResultCode -Code $state.Code } else { '(unknown)' }
            $codeText = if ($null -ne $state.PSObject.Properties['CodeText']) { [string]$state.CodeText } else { '' }
            $reason = if ($null -ne $state.PSObject.Properties['Reason']) { [string]$state.Reason } else { '' }

            throw "WDP installation failed. Code: $codeDisplay; CodeText: $codeText; Reason: $reason"
        }
        finally {
            $stateResponse.Dispose()
        }
    }

    throw "Timed out after ${InstallTimeoutSeconds}s waiting for WDP installation to complete."
}
finally {
    $client.Dispose()
    $handler.Dispose()
}
