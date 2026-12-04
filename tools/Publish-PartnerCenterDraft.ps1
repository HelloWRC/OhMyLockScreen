param(
    [Parameter(Mandatory)]
    [string]$AppId,

    [Parameter(Mandatory)]
    [string]$PackagePath,

    [string]$ChangelogPath = ''
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if (-not (Test-Path -LiteralPath $PackagePath)) {
    throw "Store package not found at '$PackagePath'."
}

$resolvedPackagePath = (Resolve-Path -LiteralPath $PackagePath).Path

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
$submissionRaw = (& msstore submission get $AppId) | Out-String
if ($LASTEXITCODE -ne 0) {
    throw "msstore submission get failed with exit code $LASTEXITCODE."
}

$submission = $submissionRaw | ConvertFrom-Json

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
    exit 0
}

$updatedJson = $submission | ConvertTo-Json -Depth 100 -Compress
Write-Host "Updating draft submission releaseNotes for locales: $($updatedLocales -join ', ')..."
& msstore submission update $AppId $updatedJson
if ($LASTEXITCODE -ne 0) {
    throw "msstore submission update failed with exit code $LASTEXITCODE."
}

Write-Host 'Partner Center draft submission updated successfully (not committed).'
