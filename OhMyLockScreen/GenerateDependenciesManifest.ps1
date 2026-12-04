param(
    [Parameter(Mandatory = $true)]
    [string]$AssetsFile,

    [Parameter(Mandatory = $true)]
    [string]$OutputPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if (-not (Test-Path -LiteralPath $AssetsFile)) {
    throw "Project assets file not found: $AssetsFile"
}

$assets = Get-Content -LiteralPath $AssetsFile -Raw -Encoding UTF8 | ConvertFrom-Json

$packageFolders = @()
if ($null -ne $assets.packageFolders) {
    foreach ($folderProp in $assets.packageFolders.PSObject.Properties) {
        if (-not [string]::IsNullOrWhiteSpace($folderProp.Name)) {
            $packageFolders += $folderProp.Name
        }
    }
}

function Get-XmlChildText {
    param(
        [System.Xml.XmlElement]$Parent,
        [string]$LocalName
    )

    if ($null -eq $Parent) {
        return $null
    }

    foreach ($node in $Parent.ChildNodes) {
        if ($node.NodeType -eq [System.Xml.XmlNodeType]::Element -and $node.LocalName -eq $LocalName) {
            $text = $node.InnerText
            if (-not [string]::IsNullOrWhiteSpace($text)) {
                return $text.Trim()
            }
            return $null
        }
    }

    return $null
}

function Get-XmlChildElement {
    param(
        [System.Xml.XmlElement]$Parent,
        [string]$LocalName
    )

    if ($null -eq $Parent) {
        return $null
    }

    foreach ($node in $Parent.ChildNodes) {
        if ($node.NodeType -eq [System.Xml.XmlNodeType]::Element -and $node.LocalName -eq $LocalName) {
            return [System.Xml.XmlElement]$node
        }
    }

    return $null
}

function Detect-LicenseFromFile {
    param(
        [string]$PackageDir,
        [string]$RelativeFilePath
    )

    if ([string]::IsNullOrWhiteSpace($PackageDir) -or [string]::IsNullOrWhiteSpace($RelativeFilePath)) {
        return $null
    }

    $normalized = $RelativeFilePath.Replace('/', '\').TrimStart('\')
    $fullPath = Join-Path $PackageDir $normalized
    if (-not (Test-Path -LiteralPath $fullPath -PathType Leaf)) {
        return $null
    }

    try {
        $text = Get-Content -LiteralPath $fullPath -Raw -Encoding UTF8
        if ([string]::IsNullOrWhiteSpace($text)) {
            return $null
        }

        $sample = if ($text.Length -gt 4096) { $text.Substring(0, 4096) } else { $text }
        if ($sample -match '(?i)\bMIT License\b|Permission is hereby granted, free of charge') {
            return 'MIT'
        }
        if ($sample -match '(?i)Apache License\s*,?\s*Version 2\.0') {
            return 'Apache-2.0'
        }
        if ($sample -match '(?i)MICROSOFT SOFTWARE LICENSE TERMS') {
            return 'Microsoft Software License Terms'
        }
        if ($sample -match '(?i)GNU LESSER GENERAL PUBLIC LICENSE\s+Version 3') {
            return 'LGPL-3.0'
        }
        if ($sample -match '(?i)GNU LESSER GENERAL PUBLIC LICENSE\s+Version 2\.1') {
            return 'LGPL-2.1'
        }
        if ($sample -match '(?i)GNU GENERAL PUBLIC LICENSE\s+Version 3') {
            return 'GPL-3.0'
        }
        if ($sample -match '(?i)Mozilla Public License\s+Version 2\.0') {
            return 'MPL-2.0'
        }
        if ($sample -match '(?i)Neither the name of .+ nor the names of its contributors') {
            return 'BSD-3-Clause'
        }
        if ($sample -match '(?i)Redistribution and use in source and binary forms') {
            return 'BSD-2-Clause'
        }
    }
    catch {
        return $null
    }

    return $null
}

function Is-DeprecatedLicenseUrl {
    param([string]$Url)

    if ([string]::IsNullOrWhiteSpace($Url)) {
        return $false
    }

    return $Url.Trim().TrimEnd('/') -ieq 'https://aka.ms/deprecateLicenseUrl' -or
           $Url.Trim().TrimEnd('/') -ieq 'http://aka.ms/deprecateLicenseUrl'
}

$seen = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
$entries = [System.Collections.Generic.List[object]]::new()

if ($null -ne $assets.libraries) {
    foreach ($libProp in $assets.libraries.PSObject.Properties) {
        $lib = $libProp.Value
        if ($null -eq $lib -or $lib.type -ne 'package') {
            continue
        }

        $nameParts = $libProp.Name -split '/', 2
        $fallbackId = $nameParts[0]
        $fallbackVersion = if ($nameParts.Length -gt 1) { $nameParts[1] } else { '' }
        $relativePath = [string]$lib.path

        $packageDir = $null
        $nuspecPath = $null
        foreach ($folder in $packageFolders) {
            $candidateDir = Join-Path $folder $relativePath
            $candidateNuspec = Join-Path $candidateDir ($fallbackId.ToLowerInvariant() + '.nuspec')
            if (Test-Path -LiteralPath $candidateNuspec -PathType Leaf) {
                $packageDir = $candidateDir
                $nuspecPath = $candidateNuspec
                break
            }
            if (Test-Path -LiteralPath $candidateDir -PathType Container) {
                $anyNuspec = Get-ChildItem -LiteralPath $candidateDir -Filter '*.nuspec' -File -ErrorAction SilentlyContinue | Select-Object -First 1
                if ($null -ne $anyNuspec) {
                    $packageDir = $candidateDir
                    $nuspecPath = $anyNuspec.FullName
                    break
                }
            }
        }

        $packageId = $fallbackId
        $packageVersion = $fallbackVersion
        $projectUrl = $null
        $authors = ''
        $description = $null
        $copyright = $null
        $license = $null
        $licenseUrl = $null
        $origin = 2

        if ($null -ne $nuspecPath) {
            $xml = [System.Xml.XmlDocument]::new()
            $xml.Load($nuspecPath)
            $metadata = Get-XmlChildElement -Parent $xml.DocumentElement -LocalName 'metadata'

            if ($null -ne $metadata) {
                $idText = Get-XmlChildText -Parent $metadata -LocalName 'id'
                if (-not [string]::IsNullOrWhiteSpace($idText)) { $packageId = $idText }

                $versionText = Get-XmlChildText -Parent $metadata -LocalName 'version'
                if (-not [string]::IsNullOrWhiteSpace($versionText)) { $packageVersion = $versionText }

                $projectUrl = Get-XmlChildText -Parent $metadata -LocalName 'projectUrl'
                if ([string]::IsNullOrWhiteSpace($projectUrl)) {
                    $repoElement = Get-XmlChildElement -Parent $metadata -LocalName 'repository'
                    if ($null -ne $repoElement) {
                        $repoUrl = $repoElement.GetAttribute('url')
                        if (-not [string]::IsNullOrWhiteSpace($repoUrl)) {
                            $projectUrl = $repoUrl.Trim()
                        }
                    }
                }

                $authorsText = Get-XmlChildText -Parent $metadata -LocalName 'authors'
                if (-not [string]::IsNullOrWhiteSpace($authorsText)) { $authors = $authorsText }

                $description = Get-XmlChildText -Parent $metadata -LocalName 'description'
                $copyright = Get-XmlChildText -Parent $metadata -LocalName 'copyright'

                $rawLicenseUrl = Get-XmlChildText -Parent $metadata -LocalName 'licenseUrl'
                $licenseElement = Get-XmlChildElement -Parent $metadata -LocalName 'license'

                if ($null -ne $licenseElement) {
                    $licenseType = $licenseElement.GetAttribute('type')
                    $licenseValue = if ($null -ne $licenseElement.InnerText) { $licenseElement.InnerText.Trim() } else { '' }

                    if ($licenseType -ieq 'expression' -and -not [string]::IsNullOrWhiteSpace($licenseValue)) {
                        $license = $licenseValue
                        $licenseUrl = if (-not [string]::IsNullOrWhiteSpace($rawLicenseUrl) -and -not (Is-DeprecatedLicenseUrl $rawLicenseUrl)) {
                            $rawLicenseUrl
                        }
                        else {
                            "https://licenses.nuget.org/$([System.Uri]::EscapeDataString($licenseValue))"
                        }
                        $origin = 0
                    }
                    elseif ($licenseType -ieq 'file') {
                        $detected = Detect-LicenseFromFile -PackageDir $packageDir -RelativeFilePath $licenseValue
                        $license = if (-not [string]::IsNullOrWhiteSpace($detected)) { $detected } elseif (-not [string]::IsNullOrWhiteSpace($licenseValue)) { $licenseValue } else { $null }
                        if (-not [string]::IsNullOrWhiteSpace($rawLicenseUrl) -and -not (Is-DeprecatedLicenseUrl $rawLicenseUrl)) {
                            $licenseUrl = $rawLicenseUrl
                        }
                        $origin = 5
                    }
                }
                elseif (-not [string]::IsNullOrWhiteSpace($rawLicenseUrl) -and -not (Is-DeprecatedLicenseUrl $rawLicenseUrl)) {
                    $license = $rawLicenseUrl
                    $licenseUrl = $rawLicenseUrl
                    $origin = 1
                }
            }
        }

        $dedupKey = "$packageId|$packageVersion"
        if (-not $seen.Add($dedupKey)) {
            continue
        }

        $entry = [ordered]@{
            PackageId                = $packageId
            PackageVersion           = $packageVersion
            PackageProjectUrl        = $projectUrl
            Authors                  = $authors
            Description              = $description
            Copyright                = $copyright
            License                  = $license
            LicenseUrl               = $licenseUrl
            LicenseInformationOrigin = $origin
        }
        $entries.Add($entry)
    }
}

$sorted = @($entries | Sort-Object -Property @{ Expression = { $_.PackageId }; Ascending = $true }, @{ Expression = { $_.PackageVersion }; Ascending = $true })
$json = if ($sorted.Count -eq 0) {
    '[]'
}
elseif ($sorted.Count -eq 1) {
    '[' + (ConvertTo-Json -InputObject $sorted[0] -Depth 4 -Compress) + ']'
}
else {
    ConvertTo-Json -InputObject $sorted -Depth 4 -Compress
}

$outputDir = [System.IO.Path]::GetDirectoryName([System.IO.Path]::GetFullPath($OutputPath))
if (-not [string]::IsNullOrWhiteSpace($outputDir) -and -not (Test-Path -LiteralPath $outputDir)) {
    [System.IO.Directory]::CreateDirectory($outputDir) | Out-Null
}

$utf8NoBom = [System.Text.UTF8Encoding]::new($false)
$existing = if (Test-Path -LiteralPath $OutputPath -PathType Leaf) {
    [System.IO.File]::ReadAllText($OutputPath, $utf8NoBom)
}
else {
    $null
}

if ($existing -cne $json) {
    [System.IO.File]::WriteAllText($OutputPath, $json, $utf8NoBom)
}
