param(
    [ValidateSet("Release", "Debug")]
    [string] $Configuration = "Release",
    [ValidateSet("x64")]
    [string] $Platform = "x64",
    [switch] $SkipNativeRebuild,
    [switch] $SkipRuntimeBootstrap,
    [switch] $NoRestore,
    [string] $ScrcpyArchivePath = "",
    [string] $Msys2Root = "",
    [string] $SignCertPath = "",
    [string] $SignCertThumbprint = "",
    [string] $TimestampUrl = "http://timestamp.digicert.com",
    [string] $GpgKeyId = "",
    [switch] $PreflightOnly
)

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..\..")
$devRoot = Join-Path $repoRoot "_dev"
$projectPath = Join-Path $devRoot "_app\Mirrly\Mirrly.csproj"
$nativeBuildScript = Join-Path $devRoot "_native\Mirrly.Native\build-native.ps1"
$preflightScript = Join-Path $devRoot "scripts\preflight-release.ps1"
$runtimeBootstrapScript = Join-Path $devRoot "scripts\bootstrap-runtime-inputs.ps1"
$runtimeZipPath = Join-Path $devRoot "_app\Mirrly\RuntimeAssets\mirrly-runtime.zip"
$runtimeStage = Join-Path $repoRoot "_tmp\mirrly-runtime-stage"
$releaseRoot = Join-Path $repoRoot "_release"
$portableRoot = Join-Path $releaseRoot "Mirrly-Portable"
$portableRuntimeRoot = Join-Path $portableRoot "MirrlyRuntime"
$releaseZipPath = Join-Path $releaseRoot "Mirrly-Portable-win-x64.zip"
$dotnetCliHome = Join-Path $repoRoot ".dotnet-cli-home"
$existingNativeBundle = Join-Path $devRoot "_native\scrcpy-engine\Mirrly.Native.dll"

function Assert-InRepo([string] $Path) {
    $resolved = [System.IO.Path]::GetFullPath($Path)
    $root = [System.IO.Path]::GetFullPath($repoRoot)
    if (-not $resolved.StartsWith($root, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing to operate outside repository: $resolved"
    }
}

function Reset-Directory([string] $Path) {
    Assert-InRepo $Path
    if (Test-Path -LiteralPath $Path) {
        Remove-Item -LiteralPath $Path -Recurse -Force
    }

    New-Item -ItemType Directory -Force -Path $Path | Out-Null
}

function Copy-RequiredFile([string] $Source, [string] $Destination) {
    if (-not (Test-Path -LiteralPath $Source)) {
        throw "Missing required release input: $Source"
    }

    New-Item -ItemType Directory -Force -Path (Split-Path $Destination) | Out-Null
    Copy-Item -LiteralPath $Source -Destination $Destination -Force
}

function Get-FileSha256Hex([string] $Path) {
    if (-not (Test-Path -LiteralPath $Path)) {
        throw "Cannot hash missing file: $Path"
    }

    $hash = Get-FileHash -LiteralPath $Path -Algorithm SHA256
    return $hash.Hash.ToUpperInvariant()
}

function Resolve-SignToolPath {
    $cmd = Get-Command "signtool.exe" -ErrorAction SilentlyContinue
    if ($null -ne $cmd) {
        return $cmd.Source
    }

    $kitsRoot = "${env:ProgramFiles(x86)}\Windows Kits\10\bin"
    if (Test-Path -LiteralPath $kitsRoot -PathType Container) {
        $candidate = Get-ChildItem -LiteralPath $kitsRoot -Filter "signtool.exe" -Recurse -File -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -match '\\x64\\signtool\.exe$' } |
            Sort-Object FullName -Descending |
            Select-Object -First 1
        if ($null -ne $candidate) {
            return $candidate.FullName
        }
    }

    throw "Authenticode signing requested, but signtool.exe was not found on PATH or under Windows Kits 10."
}

function Invoke-AuthenticodeSign([string[]] $Files) {
    if ([string]::IsNullOrWhiteSpace($SignCertPath) -and [string]::IsNullOrWhiteSpace($SignCertThumbprint)) {
        return
    }

    $signTool = Resolve-SignToolPath
    foreach ($file in $Files) {
        if (-not (Test-Path -LiteralPath $file -PathType Leaf)) {
            throw "Cannot sign missing file: $file"
        }

        $signArgs = @("sign", "/fd", "SHA256")
        if (-not [string]::IsNullOrWhiteSpace($TimestampUrl)) {
            $signArgs += @("/tr", $TimestampUrl, "/td", "SHA256")
        }

        if (-not [string]::IsNullOrWhiteSpace($SignCertPath)) {
            if (-not (Test-Path -LiteralPath $SignCertPath -PathType Leaf)) {
                throw "Signing certificate PFX not found: $SignCertPath"
            }

            $signArgs += @("/f", $SignCertPath)
            if (-not [string]::IsNullOrWhiteSpace($env:MIRRLY_SIGN_CERT_PASSWORD)) {
                $signArgs += @("/p", $env:MIRRLY_SIGN_CERT_PASSWORD)
            }
        } else {
            $signArgs += @("/sha1", $SignCertThumbprint.Trim())
        }

        $signArgs += $file
        & $signTool @signArgs
        if ($LASTEXITCODE -ne 0) {
            throw "signtool failed for '$file' with exit code $LASTEXITCODE"
        }
    }
}

if (-not (Test-Path -LiteralPath $preflightScript -PathType Leaf)) {
    throw "Missing release preflight script: $preflightScript"
}

$preflightArgs = @{
    RepoRoot             = $repoRoot.Path
    Configuration        = $Configuration
    Platform             = $Platform
    SkipNativeRebuild    = $SkipNativeRebuild.IsPresent
    SkipRuntimeBootstrap = $SkipRuntimeBootstrap.IsPresent
    NoRestore            = $NoRestore.IsPresent
}
if (-not [string]::IsNullOrWhiteSpace($ScrcpyArchivePath)) {
    $preflightArgs["ScrcpyArchivePath"] = $ScrcpyArchivePath
}
if (-not [string]::IsNullOrWhiteSpace($Msys2Root)) {
    $preflightArgs["Msys2Root"] = $Msys2Root
}
if (-not [string]::IsNullOrWhiteSpace($SignCertPath)) {
    $preflightArgs["SignCertPath"] = $SignCertPath
}
if (-not [string]::IsNullOrWhiteSpace($SignCertThumbprint)) {
    $preflightArgs["SignCertThumbprint"] = $SignCertThumbprint
}
if (-not [string]::IsNullOrWhiteSpace($GpgKeyId)) {
    $preflightArgs["GpgKeyId"] = $GpgKeyId
}

& $preflightScript @preflightArgs
if ($LASTEXITCODE -ne 0) {
    throw "Release preflight failed with exit code $LASTEXITCODE"
}
if ($PreflightOnly) {
    Write-Host "Release preflight succeeded (-PreflightOnly)."
    return
}

if (-not $SkipNativeRebuild) {
    $nativeArgs = @{
        Flavor        = "ScrcpyEngine"
        Configuration = $Configuration
    }
    if (-not [string]::IsNullOrWhiteSpace($Msys2Root)) {
        $nativeArgs["Msys2Root"] = $Msys2Root
    }

    & $nativeBuildScript @nativeArgs
} elseif (-not (Test-Path -LiteralPath $existingNativeBundle)) {
    throw "SkipNativeRebuild requested, but no existing native bundle was found: $existingNativeBundle"
}

New-Item -ItemType Directory -Force -Path $dotnetCliHome | Out-Null
$env:DOTNET_CLI_HOME = $dotnetCliHome

Reset-Directory $runtimeStage

$scrcpySource = Join-Path $devRoot "_bin\scrcpy"
$requiredScrcpyFiles = @(
    "adb.exe",
    "AdbWinApi.dll",
    "AdbWinUsbApi.dll",
    "scrcpy.png",
    "libusb-1.0.dll",
    "scrcpy-server"
)
$expectedServerSha256 = "7ADB82C9634E015DF3B34D7EEF44A2A0FDE4CD2A5D302A886E438E47F15C1739"
$missingScrcpyFile = $requiredScrcpyFiles | Where-Object {
    -not (Test-Path -LiteralPath (Join-Path $scrcpySource $_) -PathType Leaf)
} | Select-Object -First 1
$serverPath = Join-Path $scrcpySource "scrcpy-server"
$serverHashMismatch = (-not $missingScrcpyFile) -and (
    -not [string]::Equals((Get-FileSha256Hex $serverPath), $expectedServerSha256, [System.StringComparison]::OrdinalIgnoreCase)
)
if (($missingScrcpyFile -or $serverHashMismatch) -and -not $SkipRuntimeBootstrap) {
    if (-not (Test-Path -LiteralPath $runtimeBootstrapScript -PathType Leaf)) {
        throw "Missing runtime bootstrap script: $runtimeBootstrapScript"
    }

    if ([string]::IsNullOrWhiteSpace($ScrcpyArchivePath)) {
        & $runtimeBootstrapScript -DestinationDir $scrcpySource
    } else {
        & $runtimeBootstrapScript -DestinationDir $scrcpySource -SourceArchivePath $ScrcpyArchivePath
    }
    if ($LASTEXITCODE -ne 0) {
        throw "Runtime bootstrap failed with exit code $LASTEXITCODE"
    }
}

$runtimeScrcpy = Join-Path $runtimeStage "_bin\scrcpy"
foreach ($name in $requiredScrcpyFiles) {
    Copy-RequiredFile (Join-Path $scrcpySource $name) (Join-Path $runtimeScrcpy $name)
}

$runtimeNative = Join-Path $runtimeStage "_native\scrcpy-engine"
New-Item -ItemType Directory -Force -Path $runtimeNative | Out-Null
Copy-Item `
    -Path (Join-Path $devRoot "_native\scrcpy-engine\*") `
    -Destination $runtimeNative `
    -Recurse `
    -Force
Invoke-AuthenticodeSign @((Join-Path $runtimeNative "Mirrly.Native.dll"))

Copy-RequiredFile `
    (Join-Path $devRoot "_support\config\mirrly-settings.ini") `
    (Join-Path $runtimeStage "_support\config\mirrly-settings.ini")
Copy-RequiredFile `
    (Join-Path $devRoot "_support\config\scrcpy-settings.ini") `
    (Join-Path $runtimeStage "_support\config\scrcpy-settings.ini")
New-Item -ItemType Directory -Force -Path (Join-Path $runtimeStage "_support\wifi-debug\state") | Out-Null
Set-Content -LiteralPath (Join-Path $runtimeStage "_support\wifi-debug\state\.gitkeep") -Value "" -Encoding UTF8
New-Item -ItemType Directory -Force -Path (Join-Path $runtimeStage "_support\captures\screenshots") | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $runtimeStage "_support\tools") | Out-Null
Copy-RequiredFile `
    (Join-Path $devRoot "scripts\run-visual-audio-matrix.ps1") `
    (Join-Path $runtimeStage "_support\tools\run-visual-audio-matrix.ps1")

$managedManifestDirs = @(
    "_bin",
    "_native",
    "_support\tools"
)
$manifestFiles = [ordered]@{}
$stageResolved = [System.IO.Path]::GetFullPath($runtimeStage)
$managedEntries = foreach ($relDir in $managedManifestDirs) {
    $dirPath = Join-Path $stageResolved $relDir
    if (Test-Path -LiteralPath $dirPath) {
        Get-ChildItem -LiteralPath $dirPath -Recurse -File
    }
}
foreach ($file in ($managedEntries | Sort-Object { [System.IO.Path]::GetRelativePath($stageResolved, $_.FullName).Replace('\', '/') })) {
    $relPath = [System.IO.Path]::GetRelativePath($stageResolved, $file.FullName).Replace('\', '/')
    $manifestFiles[$relPath] = Get-FileSha256Hex $file.FullName
}
$manifestJson = ([ordered]@{
    version = 1
    files   = $manifestFiles
} | ConvertTo-Json -Depth 4)
[System.IO.File]::WriteAllText(
    (Join-Path $runtimeStage ".runtime-manifest.json"),
    $manifestJson,
    [System.Text.UTF8Encoding]::new($false))

New-Item -ItemType Directory -Force -Path (Split-Path $runtimeZipPath) | Out-Null
if (Test-Path -LiteralPath $runtimeZipPath) {
    Remove-Item -LiteralPath $runtimeZipPath -Force
}
Compress-Archive -Path (Join-Path $runtimeStage "*") -DestinationPath $runtimeZipPath -CompressionLevel Optimal
$runtimeStamp = "mirrly-runtime:{0}" -f (Get-FileSha256Hex $runtimeZipPath)

$publishRoot = Join-Path $devRoot "_app\Mirrly\bin\$Configuration\net10.0-windows10.0.26100.0\win-x64\publish-unpacked"
Reset-Directory $publishRoot
$publishDirArg = ($publishRoot.Replace('\', '/').TrimEnd('/') + '/')
$publishArgs = @(
    "publish",
    $projectPath,
    "-c", $Configuration,
    "-p:Platform=$Platform",
    "-p:RuntimeIdentifier=win-x64",
    "-p:PublishProfile=win-x64-unpacked",
    "-p:PublishDir=$publishDirArg"
)
if ($NoRestore) {
    $publishArgs += "--no-restore"
}

& dotnet @publishArgs
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE"
}

$buildOutRoot = Join-Path $devRoot "_app\Mirrly\bin\$Platform\$Configuration\net10.0-windows10.0.26100.0\win-x64"
if (Test-Path -LiteralPath $buildOutRoot -PathType Container) {
    foreach ($xbfFile in (Get-ChildItem -LiteralPath $buildOutRoot -Filter "*.xbf" -Recurse -File)) {
        $relXbf = [System.IO.Path]::GetRelativePath($buildOutRoot, $xbfFile.FullName)
        $destXbf = Join-Path $publishRoot $relXbf
        if (-not (Test-Path -LiteralPath $destXbf -PathType Leaf)) {
            New-Item -ItemType Directory -Force -Path (Split-Path $destXbf) | Out-Null
            Copy-Item -LiteralPath $xbfFile.FullName -Destination $destXbf -Force
        }
    }
}

$requiredUnpacked = @(
    "Mirrly.exe",
    "Microsoft.ui.xaml.dll",
    "Mirrly.pri",
    "App.xbf",
    "MainWindow.xbf",
    "Pages\SettingsPage.xbf",
    "Assets\AppIcon.ico"
)
foreach ($rel in $requiredUnpacked) {
    $checkPath = Join-Path $publishRoot $rel
    if (-not (Test-Path -LiteralPath $checkPath -PathType Leaf)) {
        throw "Unpacked publish missing required file: $checkPath"
    }
}

Reset-Directory $portableRoot
Copy-Item -Path (Join-Path $publishRoot "*") -Destination $portableRoot -Recurse -Force
Invoke-AuthenticodeSign @((Join-Path $portableRoot "Mirrly.exe"))

Copy-Item -LiteralPath $runtimeStage -Destination $portableRuntimeRoot -Recurse -Force
Set-Content -LiteralPath (Join-Path $portableRuntimeRoot ".runtime-stamp") -Value $runtimeStamp -Encoding UTF8

$readme = @"
Mirrly Portable win-x64 (Unpacked)

Run Mirrly.exe.
All WinUI 3 / Windows App SDK files sit next to Mirrly.exe for reliable startup without %TEMP% extraction issues.
The bundled MirrlyRuntime directory contains the native Mirrly engine, ADB tools, scrcpy-server, Wi-Fi pairing assets, and product settings.

If Mirrly fails to start on a clean Windows PC, run Mirrly-Setup-win-x64.exe (or install Microsoft Visual C++ 2015-2022 Redistributable x64).

scrcpy.exe is intentionally not shipped in this runtime. Normal streaming is owned by Mirrly.Native.
"@
Set-Content -LiteralPath (Join-Path $portableRoot "README.txt") -Value $readme -Encoding UTF8

$sizeReport = Get-ChildItem -LiteralPath $portableRoot -Recurse -File |
    Sort-Object Length -Descending |
    Select-Object @{ Name = "SizeMB"; Expression = { "{0:N2}" -f ($_.Length / 1MB) } }, FullName |
    Out-String
Set-Content -LiteralPath (Join-Path $portableRoot "SIZE-REPORT.txt") -Value $sizeReport -Encoding UTF8

if (Test-Path -LiteralPath $releaseZipPath) {
    Remove-Item -LiteralPath $releaseZipPath -Force
}
Compress-Archive -Path $portableRoot -DestinationPath $releaseZipPath -CompressionLevel Optimal
if (Test-Path -LiteralPath $runtimeStage) {
    Remove-Item -LiteralPath $runtimeStage -Recurse -Force
}

$checksumFiles = [System.Collections.Generic.List[string]]::new()
$checksumFiles.Add($releaseZipPath)
$setupExeRelease = Join-Path $releaseRoot "Mirrly-Setup-win-x64.exe"
if (Test-Path -LiteralPath $setupExeRelease -PathType Leaf) {
    $checksumFiles.Add($setupExeRelease)
}
$checksumFiles.Add((Join-Path $portableRoot "Mirrly.exe"))
$checksumFiles.Add((Join-Path $portableRuntimeRoot "_native\scrcpy-engine\Mirrly.Native.dll"))
$checksumFiles.Add((Join-Path $portableRuntimeRoot "_bin\scrcpy\scrcpy-server"))
$releaseResolved = [System.IO.Path]::GetFullPath($releaseRoot)
$checksumLines = foreach ($itemPath in $checksumFiles) {
    $hashLower = (Get-FileSha256Hex $itemPath).ToLowerInvariant()
    $relItemPath = [System.IO.Path]::GetRelativePath($releaseResolved, $itemPath).Replace('\', '/')
    "$hashLower  $relItemPath"
}
$checksumsPath = Join-Path $releaseRoot "SHA256SUMS.txt"
[System.IO.File]::WriteAllText(
    $checksumsPath,
    ($checksumLines -join "`n") + "`n",
    [System.Text.UTF8Encoding]::new($false))

$effectiveGpgKey = if (-not [string]::IsNullOrWhiteSpace($GpgKeyId)) {
    $GpgKeyId.Trim()
} elseif (-not [string]::IsNullOrWhiteSpace($env:MIRRLY_GPG_KEY_ID)) {
    $env:MIRRLY_GPG_KEY_ID.Trim()
} else {
    ""
}
if (-not [string]::IsNullOrWhiteSpace($effectiveGpgKey)) {
    $gpgCmd = Get-Command "gpg" -ErrorAction SilentlyContinue
    if ($null -eq $gpgCmd) {
        throw "GPG signing requested for key '$effectiveGpgKey', but gpg was not found on PATH."
    }

    $checksumsAscPath = "$checksumsPath.asc"
    if (Test-Path -LiteralPath $checksumsAscPath) {
        Remove-Item -LiteralPath $checksumsAscPath -Force
    }
    & $gpgCmd.Source --batch --yes --armor --detach-sign --local-user $effectiveGpgKey --output $checksumsAscPath $checksumsPath
    if ($LASTEXITCODE -ne 0) {
        throw "gpg detached signing failed with exit code $LASTEXITCODE"
    }
}

Write-Host "Portable release updated: $releaseZipPath"
Write-Host "Release checksums written: $checksumsPath"
