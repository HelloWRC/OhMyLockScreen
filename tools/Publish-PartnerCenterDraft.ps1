param(
    [Parameter(Mandatory)]
    [string]$AppId,

    [Parameter(Mandatory)]
    [string]$PackagePath,

    [string]$ChangelogPath = ''
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Get-PartnerCenterDraft {
    $submissionRaw = (& msstore submission get $AppId) | Out-String
    if ($LASTEXITCODE -ne 0) {
        throw "msstore submission get failed with exit code $LASTEXITCODE."
    }

    # The CLI can fall back to the last published submission when there is no draft.
    $draft = $submissionRaw | ConvertFrom-Json
    if (-not $draft.Id -or $draft.Status -ne 'PendingCommit') {
        throw "Expected a pending Partner Center draft, got '$($draft.Status)'."
    }

    return $draft
}

function Get-StagedPackageHash {
    param(
        [uri]$UploadUrl,
        [string]$FileName
    )

    if ($UploadUrl.Scheme -ne 'https' -or $UploadUrl.Host -notlike '*.blob.core.windows.net') {
        throw 'Expected an Azure Blob Storage URL for the draft.'
    }

    $archive = $null
    $stream = $null
    $archivePath = [IO.Path]::GetTempFileName()
    try {
        try {
            Invoke-WebRequest -Uri $UploadUrl -OutFile $archivePath -MaximumRedirection 0 -Verbose:$false
        }
        catch {
            # The request URL contains the draft's SAS token.
            throw "Could not download the staged ZIP for verification ($($_.Exception.GetType().Name))."
        }

        $archive = [IO.Compression.ZipFile]::OpenRead($archivePath)
        $entries = @($archive.Entries | Where-Object FullName -CEQ $FileName)
        if ($entries.Count -ne 1) {
            throw "Expected exactly one '$FileName' in the staged ZIP, found $($entries.Count)."
        }

        $stream = $entries[0].Open()
        return (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash
    }
    finally {
        ${stream}?.Dispose()
        ${archive}?.Dispose()
        Remove-Item -LiteralPath $archivePath -Force
    }
}

if (-not (Test-Path -LiteralPath $PackagePath -PathType Leaf)) {
    throw "Store package not found at '$PackagePath'."
}

$resolvedPackagePath = (Resolve-Path -LiteralPath $PackagePath).Path
$packageName = [IO.Path]::GetFileName($resolvedPackagePath)
$packageHash = (Get-FileHash -LiteralPath $resolvedPackagePath -Algorithm SHA256).Hash

$releaseNotes = ''
if (-not [string]::IsNullOrWhiteSpace($ChangelogPath) -and (Test-Path -LiteralPath $ChangelogPath)) {
    $releaseNotes = (Get-Content -LiteralPath $ChangelogPath -Raw -Encoding utf8).Trim()
    Write-Host "Loaded Partner Center release notes from '$ChangelogPath' ($($releaseNotes.Length) chars)."
}
else {
    Write-Host 'Changelog file not found; Partner Center release notes will be left empty.'
}

Write-Host "Uploading '$resolvedPackagePath' to Partner Center (AppId: $AppId) as draft (--noCommit)..."
& msstore publish $resolvedPackagePath --appId $AppId --noCommit
if ($LASTEXITCODE -ne 0) {
    throw "msstore publish failed with exit code $LASTEXITCODE."
}

Write-Host 'Fetching current Partner Center draft submission to update release notes...'
$submission = Get-PartnerCenterDraft

# Locate listings dictionary across Partner Center submission schema variants.
$listings = $null
if ($null -ne $submission.PSObject.Properties['listings']) {
    $listings = $submission.listings
}
elseif ($null -ne $submission.PSObject.Properties['metadata'] -and
        $null -ne $submission.metadata -and
        $null -ne $submission.metadata.PSObject.Properties['listings']) {
    $listings = $submission.metadata.listings
}

if ($null -eq $listings) {
    throw 'Could not locate listings in Partner Center submission JSON.'
}

$updatedLocales = @()
foreach ($localeProp in $listings.PSObject.Properties) {
    $listing = $localeProp.Value
    if ($null -ne $listing -and $null -ne $listing.PSObject.Properties['baseListing'] -and $null -ne $listing.baseListing) {
        $baseListing = $listing.baseListing
        if ($null -ne $baseListing.PSObject.Properties['releaseNotes']) {
            $baseListing.releaseNotes = $releaseNotes
        }
        else {
            $baseListing | Add-Member -NotePropertyName 'releaseNotes' -NotePropertyValue $releaseNotes
        }
        $updatedLocales += $localeProp.Name
    }
}

if ($updatedLocales.Count -eq 0) {
    Write-Warning 'No baseListing entries found in submission; skipping releaseNotes update.'
}
else {
    $updatedJson = $submission | ConvertTo-Json -Depth 100 -Compress
    Write-Host "Updating draft submission releaseNotes for locales: $($updatedLocales -join ', ')..."
    & msstore submission update $AppId $updatedJson | Out-Null
    if ($LASTEXITCODE -ne 0) {
        throw "msstore submission update failed with exit code $LASTEXITCODE."
    }

    $draftId = $submission.Id
    $submission = Get-PartnerCenterDraft
    if ($submission.Id -ne $draftId) {
        throw 'The Partner Center draft changed during the release notes update.'
    }
}

Write-Host "Verifying '$packageName' in Partner Center draft $($submission.Id)..."
$verificationResult = '**上传校验失败**，请查看步骤日志。'
try {
    $matchesInDraft = @($submission.ApplicationPackages | Where-Object FileName -CEQ $packageName)
    if ($matchesInDraft.Count -ne 1 -or $matchesInDraft[0].FileStatus -ne 'PendingUpload') {
        throw "Expected one PendingUpload entry for '$packageName' in the draft."
    }

    $stagedHash = Get-StagedPackageHash -UploadUrl $submission.FileUploadUrl -FileName $packageName
    if ($stagedHash -ne $packageHash) {
        throw "SHA-256 mismatch for '$packageName' in the staged ZIP."
    }

    $verificationResult = "**上传校验通过**，暂存包与构建包的 SHA-256 一致 ``$packageHash``"
    Write-Host "Verified '$packageName' (SHA-256: $packageHash). Draft has not been submitted for certification."
}
finally {
    if ($env:GITHUB_STEP_SUMMARY) {
        $summary = @(
            '## Microsoft Store 草稿'
            ''
            "草稿 $($submission.Id) 尚未通过 API 提交。以下包列表来自草稿 API。"
            ''
            "本次构建包 ``$packageName``"
            ''
            $verificationResult
            ''
            '校验仅覆盖暂存文件，无法确认在 Partner Center 网页送审时是否会包含新包。'
            ''
            '| 应用包 | 商店 API 状态 |'
            '| --- | --- |'
            foreach ($package in $submission.ApplicationPackages) {
                "| ``$($package.FileName)`` | $($package.FileStatus) |"
            }
        )
        Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Value $summary -Encoding utf8
    }
}
