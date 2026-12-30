param(
    [string]$Rid = $(if ([Environment]::Is64BitOperatingSystem) { "win-x64" } else { "win-x86" }),
    [string]$CacheRoot = $(if ($env:TIDYMEMO_EXIFTOOL_CACHE) { $env:TIDYMEMO_EXIFTOOL_CACHE } else { Join-Path (Split-Path -Parent $PSScriptRoot) ".cache\exiftool" })
)

$ErrorActionPreference = "Stop"

$manifestPath = if ($env:EXIFTOOL_MANIFEST) { $env:EXIFTOOL_MANIFEST } else { Join-Path $PSScriptRoot "exiftool-manifest.json" }
$manifest = Get-Content -Raw -Path $manifestPath | ConvertFrom-Json
$platform = $manifest.platforms.$Rid
if (-not $platform) {
    throw "Platform '$Rid' not found in $manifestPath"
}

$version = $manifest.version
$expectedSha = $platform.sha256.ToLowerInvariant()
$archiveDir = Join-Path $CacheRoot "archives\$version"
$installDir = Join-Path $CacheRoot "install\$version\$Rid"
$archivePath = Join-Path $archiveDir $platform.archiveName
$markerPath = Join-Path $installDir ".verified.sha256"
$execPath = Join-Path $installDir $platform.executableRelativePath

if ((Test-Path -LiteralPath $execPath) -and (Test-Path -LiteralPath $markerPath)) {
    $marker = (Get-Content -Raw -Path $markerPath).Trim().ToLowerInvariant()
    if ($marker -eq $expectedSha) {
        Write-Output $execPath
        exit 0
    }
}

New-Item -ItemType Directory -Force -Path $archiveDir | Out-Null

if (Test-Path -LiteralPath $archivePath) {
    $existingSha = (Get-FileHash -Algorithm SHA256 -Path $archivePath).Hash.ToLowerInvariant()
    if ($existingSha -ne $expectedSha) {
        Remove-Item -Force -Path $archivePath
    }
}

if (-not (Test-Path -LiteralPath $archivePath)) {
    $downloaded = $false
    $tmpPath = "$archivePath.download.$PID"
    foreach ($url in $platform.urls) {
        try {
            Write-Host "Downloading ExifTool $version from $url..."
            Invoke-WebRequest -Uri $url -OutFile $tmpPath -UseBasicParsing
            $actualSha = (Get-FileHash -Algorithm SHA256 -Path $tmpPath).Hash.ToLowerInvariant()
            if ($actualSha -eq $expectedSha) {
                Move-Item -Force -Path $tmpPath -Destination $archivePath
                $downloaded = $true
                break
            }
            Write-Warning "Checksum mismatch from $url (expected $expectedSha, got $actualSha)"
            Remove-Item -Force -ErrorAction SilentlyContinue -Path $tmpPath
        }
        catch {
            Remove-Item -Force -ErrorAction SilentlyContinue -Path $tmpPath
        }
    }
    if (-not $downloaded) {
        throw "Failed to download verified ExifTool $version archive."
    }
}

$stagingDir = "$installDir.staging.$PID"
if (Test-Path -LiteralPath $stagingDir) { Remove-Item -Recurse -Force -Path $stagingDir }
New-Item -ItemType Directory -Force -Path $stagingDir | Out-Null

Expand-Archive -Path $archivePath -DestinationPath $stagingDir -Force

# Flatten single top-level directory inside archive (e.g., exiftool-13.71_64/)
$entries = Get-ChildItem -Path $stagingDir
if ($entries.Count -eq 1 -and $entries[0].PSIsContainer) {
    $inner = $entries[0].FullName
    Get-ChildItem -Path $inner | Move-Item -Destination $stagingDir
    Remove-Item -Recurse -Force -Path $inner
}

if ($platform.renameExecutableFrom) {
    $sourceExe = Join-Path $stagingDir $platform.renameExecutableFrom
    $targetExe = Join-Path $stagingDir $platform.executableRelativePath
    if ((Test-Path -LiteralPath $sourceExe) -and -not (Test-Path -LiteralPath $targetExe)) {
        Move-Item -Force -Path $sourceExe -Destination $targetExe
    }
}

$stagedExec = Join-Path $stagingDir $platform.executableRelativePath
$verOutput = & $stagedExec -ver
if ($LASTEXITCODE -ne 0) {
    Remove-Item -Recurse -Force -Path $stagingDir
    throw "Extracted ExifTool failed verification (-ver)."
}

Set-Content -NoNewline -Path (Join-Path $stagingDir ".verified.sha256") -Value $expectedSha
if (Test-Path -LiteralPath $installDir) { Remove-Item -Recurse -Force -Path $installDir }
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $installDir) | Out-Null
Move-Item -Force -Path $stagingDir -Destination $installDir

Write-Output $execPath
