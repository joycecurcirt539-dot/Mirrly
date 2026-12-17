param(
    [string] $DestinationDir = "",
    [string] $SourceArchivePath = "",
    [string] $CacheDir = "",
    [switch] $Force
)

$ErrorActionPreference = "Stop"

$ScrcpyVersion = "5.1"
$ArchiveFileName = "scrcpy-win64-v$ScrcpyVersion.zip"
$ArchiveUrl = "https://github.com/Genymobile/scrcpy/releases/download/v$ScrcpyVersion/$ArchiveFileName"
$ExpectedArchiveSha256 = "C605B06A5875F54DCCEECC499DCEE0ECA0E3102ECFACF738660C12DBCBDC78D4"
$ExpectedServerSha256 = "7ADB82C9634E015DF3B34D7EEF44A2A0FDE4CD2A5D302A886E438E47F15C1739"

$RequiredFiles = @(
    "adb.exe",
    "AdbWinApi.dll",
    "AdbWinUsbApi.dll",
    "scrcpy.png",
    "libusb-1.0.dll",
    "scrcpy-server"
)

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..\..")
if ([string]::IsNullOrWhiteSpace($DestinationDir)) {
    $DestinationDir = Join-Path $repoRoot "_dev\_bin\scrcpy"
}
if ([string]::IsNullOrWhiteSpace($CacheDir)) {
    $CacheDir = Join-Path $repoRoot "_tmp\bootstrap-cache"
}

function Get-FileSha256Upper([string] $Path) {
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToUpperInvariant()
}

function Test-DestinationReady([string] $DestDir) {
    if (-not (Test-Path -LiteralPath $DestDir -PathType Container)) {
        return $false
    }

    foreach ($name in $RequiredFiles) {
        if (-not (Test-Path -LiteralPath (Join-Path $DestDir $name) -PathType Leaf)) {
            return $false
        }
    }

    $serverPath = Join-Path $DestDir "scrcpy-server"
    $serverHash = Get-FileSha256Upper $serverPath
    return [string]::Equals($serverHash, $ExpectedServerSha256, [System.StringComparison]::OrdinalIgnoreCase)
}

if (-not $Force -and (Test-DestinationReady $DestinationDir)) {
    Write-Host "Runtime inputs already present and verified in: $DestinationDir"
    return
}

$archiveToUse = ""
if (-not [string]::IsNullOrWhiteSpace($SourceArchivePath)) {
    if (-not (Test-Path -LiteralPath $SourceArchivePath -PathType Leaf)) {
        throw "Specified scrcpy archive was not found: $SourceArchivePath"
    }

    $actualHash = Get-FileSha256Upper $SourceArchivePath
    if (-not [string]::Equals($actualHash, $ExpectedArchiveSha256, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "SHA-256 mismatch for local archive '$SourceArchivePath'. Expected $ExpectedArchiveSha256, got $actualHash."
    }

    $archiveToUse = $SourceArchivePath
} else {
    New-Item -ItemType Directory -Force -Path $CacheDir | Out-Null
    $cachedArchive = Join-Path $CacheDir $ArchiveFileName
    $cacheValid = $false
    if ((Test-Path -LiteralPath $cachedArchive -PathType Leaf) -and -not $Force) {
        $cachedHash = Get-FileSha256Upper $cachedArchive
        if ([string]::Equals($cachedHash, $ExpectedArchiveSha256, [System.StringComparison]::OrdinalIgnoreCase)) {
            $cacheValid = $true
        }
    }

    if (-not $cacheValid) {
        $tempArchive = "$cachedArchive.$([Guid]::NewGuid().ToString('N')).part"
        try {
            Write-Host "Downloading scrcpy v$ScrcpyVersion runtime inputs from $ArchiveUrl ..."
            $previousProgressPreference = $ProgressPreference
            $ProgressPreference = "SilentlyContinue"
            try {
                Invoke-WebRequest -Uri $ArchiveUrl -OutFile $tempArchive -UseBasicParsing
            } finally {
                $ProgressPreference = $previousProgressPreference
            }

            $downloadedHash = Get-FileSha256Upper $tempArchive
            if (-not [string]::Equals($downloadedHash, $ExpectedArchiveSha256, [System.StringComparison]::OrdinalIgnoreCase)) {
                throw "SHA-256 mismatch for downloaded '$ArchiveUrl'. Expected $ExpectedArchiveSha256, got $downloadedHash."
            }

            if (Test-Path -LiteralPath $cachedArchive) {
                Remove-Item -LiteralPath $cachedArchive -Force
            }
            Move-Item -LiteralPath $tempArchive -Destination $cachedArchive -Force
        } finally {
            if (Test-Path -LiteralPath $tempArchive) {
                Remove-Item -LiteralPath $tempArchive -Force -ErrorAction SilentlyContinue
            }
        }
    }

    $archiveToUse = $cachedArchive
}

Add-Type -AssemblyName System.IO.Compression.FileSystem

New-Item -ItemType Directory -Force -Path $DestinationDir | Out-Null
$resolvedDest = [System.IO.Path]::GetFullPath($DestinationDir)
$destPrefix = $resolvedDest.TrimEnd([System.IO.Path]::DirectorySeparatorChar, [System.IO.Path]::AltDirectorySeparatorChar) + [System.IO.Path]::DirectorySeparatorChar

$allowedLookup = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
foreach ($name in $RequiredFiles) {
    [void]$allowedLookup.Add($name)
}

$extracted = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
$archive = [System.IO.Compression.ZipFile]::OpenRead($archiveToUse)
try {
    foreach ($entry in $archive.Entries) {
        if ([string]::IsNullOrEmpty($entry.Name) -or $entry.FullName.EndsWith("/") -or $entry.FullName.EndsWith("\")) {
            continue
        }

        $leafName = [System.IO.Path]::GetFileName($entry.FullName)
        if (-not $allowedLookup.Contains($leafName)) {
            continue
        }

        if ($extracted.Contains($leafName)) {
            continue
        }

        $targetPath = [System.IO.Path]::GetFullPath((Join-Path $resolvedDest $leafName))
        if (-not $targetPath.StartsWith($destPrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
            throw "Blocked unsafe archive extraction path: '$($entry.FullName)' -> '$targetPath'."
        }

        [System.IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $targetPath, $true)
        [void]$extracted.Add($leafName)
    }
} finally {
    $archive.Dispose()
}

$missingFiles = @()
foreach ($name in $RequiredFiles) {
    if (-not (Test-Path -LiteralPath (Join-Path $resolvedDest $name) -PathType Leaf)) {
        $missingFiles += $name
    }
}
if ($missingFiles.Count -gt 0) {
    throw "Archive '$archiveToUse' did not contain required files: $($missingFiles -join ', ')"
}

$extractedServerHash = Get-FileSha256Upper (Join-Path $resolvedDest "scrcpy-server")
if (-not [string]::Equals($extractedServerHash, $ExpectedServerSha256, [System.StringComparison]::OrdinalIgnoreCase)) {
    throw "SHA-256 mismatch for extracted scrcpy-server. Expected $ExpectedServerSha256, got $extractedServerHash."
}

Write-Host "Prepared $($extracted.Count) verified scrcpy v$ScrcpyVersion runtime files in: $resolvedDest"
