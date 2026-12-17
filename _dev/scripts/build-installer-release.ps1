param(
    [ValidateSet("Release", "Debug")]
    [string] $Configuration = "Release",
    [switch] $SkipNativeRebuild,
    [switch] $SkipRuntimeBootstrap,
    [switch] $NoRestore,
    [string] $ScrcpyArchivePath = "",
    [string] $Msys2Root = "",
    [string] $SignCertPath = "",
    [string] $SignCertThumbprint = "",
    [string] $TimestampUrl = "http://timestamp.digicert.com",
    [string] $GpgKeyId = ""
)

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..\..")
$devRoot = Join-Path $repoRoot "_dev"
$appProject = Join-Path $devRoot "_app\Mirrly\Mirrly.csproj"
$setupProject = Join-Path $devRoot "_installer\Mirrly.Setup\Mirrly.Setup.csproj"
$setupPayloadZip = Join-Path $devRoot "_installer\Mirrly.Setup\payload.zip"
$nativeBuildScript = Join-Path $devRoot "_native\Mirrly.Native\build-native.ps1"
$runtimeBootstrapScript = Join-Path $devRoot "scripts\bootstrap-runtime-inputs.ps1"
$runtimeZipPath = Join-Path $devRoot "_app\Mirrly\RuntimeAssets\mirrly-runtime.zip"
$runtimeStage = Join-Path $repoRoot "_tmp\mirrly-installer-runtime-stage"
$releaseRoot = Join-Path $repoRoot "_release"
$setupOutputRelease = Join-Path $releaseRoot "Mirrly-Setup-win-x64.exe"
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
        throw "Missing required input: $Source"
    }
    New-Item -ItemType Directory -Force -Path (Split-Path $Destination) | Out-Null
    Copy-Item -LiteralPath $Source -Destination $Destination -Force
}

function Get-FileSha256Hex([string] $Path) {
    if (-not (Test-Path -LiteralPath $Path)) {
        throw "Cannot hash missing file: $Path"
    }
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToUpperInvariant()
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
$missingScrcpyFile = $requiredScrcpyFiles | Where-Object {
    -not (Test-Path -LiteralPath (Join-Path $scrcpySource $_) -PathType Leaf)
} | Select-Object -First 1
if ($missingScrcpyFile -and -not $SkipRuntimeBootstrap) {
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
Copy-Item -Path (Join-Path $devRoot "_native\scrcpy-engine\*") -Destination $runtimeNative -Recurse -Force

Copy-RequiredFile (Join-Path $devRoot "_support\config\mirrly-settings.ini") (Join-Path $runtimeStage "_support\config\mirrly-settings.ini")
Copy-RequiredFile (Join-Path $devRoot "_support\config\scrcpy-settings.ini") (Join-Path $runtimeStage "_support\config\scrcpy-settings.ini")
New-Item -ItemType Directory -Force -Path (Join-Path $runtimeStage "_support\wifi-debug\state") | Out-Null
Set-Content -LiteralPath (Join-Path $runtimeStage "_support\wifi-debug\state\.gitkeep") -Value "" -Encoding UTF8
New-Item -ItemType Directory -Force -Path (Join-Path $runtimeStage "_support\captures\screenshots") | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $runtimeStage "_support\tools") | Out-Null
Copy-RequiredFile (Join-Path $devRoot "scripts\run-visual-audio-matrix.ps1") (Join-Path $runtimeStage "_support\tools\run-visual-audio-matrix.ps1")

$managedManifestDirs = @("_bin", "_native", "_support\tools")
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
[System.IO.File]::WriteAllText((Join-Path $runtimeStage ".runtime-manifest.json"), $manifestJson, [System.Text.UTF8Encoding]::new($false))

New-Item -ItemType Directory -Force -Path (Split-Path $runtimeZipPath) | Out-Null
if (Test-Path -LiteralPath $runtimeZipPath) {
    Remove-Item -LiteralPath $runtimeZipPath -Force
}
Compress-Archive -Path (Join-Path $runtimeStage "*") -DestinationPath $runtimeZipPath -CompressionLevel Optimal
if (Test-Path -LiteralPath $runtimeStage) {
    Remove-Item -LiteralPath $runtimeStage -Recurse -Force
}

$publishRoot = Join-Path $devRoot "_app\Mirrly\bin\$Configuration\net10.0-windows10.0.26100.0\win-x64\publish-unpacked"
Reset-Directory $publishRoot
$publishDirArg = ($publishRoot.Replace('\', '/').TrimEnd('/') + '/')
$publishArgs = @(
    "publish",
    $appProject,
    "-c", $Configuration,
    "-p:Platform=x64",
    "-p:RuntimeIdentifier=win-x64",
    "-p:PublishProfile=win-x64-unpacked",
    "-p:PublishDir=$publishDirArg"
)
if ($NoRestore) {
    $publishArgs += "--no-restore"
}

& dotnet @publishArgs
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish (unpacked) failed with exit code $LASTEXITCODE"
}

$buildOutRoot = Join-Path $devRoot "_app\Mirrly\bin\x64\$Configuration\net10.0-windows10.0.26100.0\win-x64"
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

foreach ($rel in @("Mirrly.exe", "Microsoft.ui.xaml.dll", "Mirrly.pri", "App.xbf", "MainWindow.xbf", "Pages\SettingsPage.xbf", "Assets\AppIcon.ico")) {
    $checkPath = Join-Path $publishRoot $rel
    if (-not (Test-Path -LiteralPath $checkPath -PathType Leaf)) {
        throw "Unpacked publish missing required file: $checkPath"
    }
}

try {
    if (Test-Path -LiteralPath $setupPayloadZip) {
        Remove-Item -LiteralPath $setupPayloadZip -Force
    }
    Compress-Archive -Path (Join-Path $publishRoot "*") -DestinationPath $setupPayloadZip -CompressionLevel Optimal

    $setupBuildArgs = @(
        "build",
        $setupProject,
        "-c", $Configuration,
        "-p:RequirePayload=true"
    )
    if ($NoRestore) {
        $setupBuildArgs += "--no-restore"
    }

    & dotnet @setupBuildArgs
    if ($LASTEXITCODE -ne 0) {
        throw "Mirrly.Setup build failed with exit code $LASTEXITCODE"
    }

    $builtSetupExe = Join-Path $devRoot "_installer\Mirrly.Setup\bin\$Configuration\net472\Mirrly-Setup.exe"
    if (-not (Test-Path -LiteralPath $builtSetupExe -PathType Leaf)) {
        throw "Missing built installer executable: $builtSetupExe"
    }

    New-Item -ItemType Directory -Force -Path $releaseRoot | Out-Null
    Copy-Item -LiteralPath $builtSetupExe -Destination $setupOutputRelease -Force
} finally {
    if (Test-Path -LiteralPath $setupPayloadZip) {
        Remove-Item -LiteralPath $setupPayloadZip -Force
    }
}

# Update SHA256SUMS.txt preserving existing portable entries alongside the installer executable.
$checksumCandidates = [System.Collections.Generic.List[string]]::new()
$portableZip = Join-Path $releaseRoot "Mirrly-Portable-win-x64.zip"
if (Test-Path -LiteralPath $portableZip -PathType Leaf) {
    $checksumCandidates.Add($portableZip)
}
$checksumCandidates.Add($setupOutputRelease)
$portableExe = Join-Path $releaseRoot "Mirrly-Portable\Mirrly.exe"
if (Test-Path -LiteralPath $portableExe -PathType Leaf) {
    $checksumCandidates.Add($portableExe)
}
$portableNative = Join-Path $releaseRoot "Mirrly-Portable\MirrlyRuntime\_native\scrcpy-engine\Mirrly.Native.dll"
if (Test-Path -LiteralPath $portableNative -PathType Leaf) {
    $checksumCandidates.Add($portableNative)
}
$portableServer = Join-Path $releaseRoot "Mirrly-Portable\MirrlyRuntime\_bin\scrcpy\scrcpy-server"
if (Test-Path -LiteralPath $portableServer -PathType Leaf) {
    $checksumCandidates.Add($portableServer)
}

$releaseResolved = [System.IO.Path]::GetFullPath($releaseRoot)
$checksumLines = foreach ($itemPath in $checksumCandidates) {
    $hashLower = (Get-FileSha256Hex $itemPath).ToLowerInvariant()
    $relItemPath = [System.IO.Path]::GetRelativePath($releaseResolved, $itemPath).Replace('\', '/')
    "$hashLower  $relItemPath"
}
$checksumsPath = Join-Path $releaseRoot "SHA256SUMS.txt"
[System.IO.File]::WriteAllText($checksumsPath, ($checksumLines -join "`n") + "`n", [System.Text.UTF8Encoding]::new($false))

Write-Host "Installer release updated: $setupOutputRelease"
Write-Host "Release checksums written: $checksumsPath"
