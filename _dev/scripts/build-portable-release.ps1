param(
    [string] $Configuration = "Release",
    [ValidateSet("x64")]
    [string] $Platform = "x64",
    [switch] $SkipNativeRebuild
)

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..\..")
$devRoot = Join-Path $repoRoot "_dev"
$projectPath = Join-Path $devRoot "_app\Mirrly\Mirrly.csproj"
$nativeBuildScript = Join-Path $devRoot "_native\Mirrly.Native\build-native.ps1"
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

if (-not $SkipNativeRebuild) {
    & $nativeBuildScript -Flavor ScrcpyEngine
} elseif (-not (Test-Path -LiteralPath $existingNativeBundle)) {
    throw "SkipNativeRebuild requested, but no existing native bundle was found: $existingNativeBundle"
}

New-Item -ItemType Directory -Force -Path $dotnetCliHome | Out-Null
$env:DOTNET_CLI_HOME = $dotnetCliHome

Reset-Directory $runtimeStage

$scrcpySource = Join-Path $devRoot "_bin\scrcpy"
$runtimeScrcpy = Join-Path $runtimeStage "_bin\scrcpy"
foreach ($name in @(
    "adb.exe",
    "AdbWinApi.dll",
    "AdbWinUsbApi.dll",
    "icon.png",
    "libusb-1.0.dll",
    "scrcpy-server"
)) {
    Copy-RequiredFile (Join-Path $scrcpySource $name) (Join-Path $runtimeScrcpy $name)
}

$runtimeNative = Join-Path $runtimeStage "_native\scrcpy-engine"
New-Item -ItemType Directory -Force -Path $runtimeNative | Out-Null
Copy-Item `
    -Path (Join-Path $devRoot "_native\scrcpy-engine\*") `
    -Destination $runtimeNative `
    -Recurse `
    -Force

Copy-RequiredFile `
    (Join-Path $devRoot "_support\config\mirrly-settings.ini") `
    (Join-Path $runtimeStage "_support\config\mirrly-settings.ini")
Copy-RequiredFile `
    (Join-Path $devRoot "_support\config\scrcpy-settings.ini") `
    (Join-Path $runtimeStage "_support\config\scrcpy-settings.ini")
$runtimeQr = Join-Path $runtimeStage "_support\wifi-debug\qrcodejs"
New-Item -ItemType Directory -Force -Path $runtimeQr | Out-Null
Copy-Item `
    -Path (Join-Path $devRoot "_support\wifi-debug\qrcodejs\*") `
    -Destination $runtimeQr `
    -Recurse `
    -Force
New-Item -ItemType Directory -Force -Path (Join-Path $runtimeStage "_support\wifi-debug\state") | Out-Null
Set-Content -LiteralPath (Join-Path $runtimeStage "_support\wifi-debug\state\.gitkeep") -Value "" -Encoding UTF8
New-Item -ItemType Directory -Force -Path (Join-Path $runtimeStage "_support\captures\screenshots") | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $runtimeStage "_support\tools") | Out-Null
Copy-RequiredFile `
    (Join-Path $devRoot "scripts\run-visual-audio-matrix.ps1") `
    (Join-Path $runtimeStage "_support\tools\run-visual-audio-matrix.ps1")

if (Test-Path -LiteralPath $runtimeZipPath) {
    Remove-Item -LiteralPath $runtimeZipPath -Force
}
Compress-Archive -Path (Join-Path $runtimeStage "*") -DestinationPath $runtimeZipPath -CompressionLevel Optimal
$runtimeStamp = "mirrly-runtime:{0}" -f (Get-FileSha256Hex $runtimeZipPath)

dotnet publish $projectPath -c $Configuration -p:Platform=$Platform -p:RuntimeIdentifier=win-x64 --no-restore
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE"
}

$publishRoot = Join-Path $devRoot "_app\Mirrly\bin\$Configuration\net10.0-windows10.0.26100.0\win-x64\publish"
Reset-Directory $portableRoot
Copy-RequiredFile (Join-Path $publishRoot "Mirrly.exe") (Join-Path $portableRoot "Mirrly.exe")

Copy-Item -LiteralPath $runtimeStage -Destination $portableRuntimeRoot -Recurse -Force
Set-Content -LiteralPath (Join-Path $portableRuntimeRoot ".runtime-stamp") -Value $runtimeStamp -Encoding UTF8

$readme = @"
Mirrly Portable win-x64

Run Mirrly.exe.
The bundled MirrlyRuntime directory contains the native Mirrly engine, ADB tools, scrcpy-server, Wi-Fi pairing assets, and product settings.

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

Write-Host "Portable release updated: $releaseZipPath"
