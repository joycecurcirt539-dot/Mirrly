param(
    [ValidateSet("Scaffold", "ScrcpyEngine")]
    [string] $Flavor = "Scaffold"
)

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..\..\..")
$sourceDir = Resolve-Path $PSScriptRoot
$msysBash = "C:\msys64\usr\bin\bash.exe"

if (-not (Test-Path $msysBash)) {
    throw "MSYS2 bash was not found at $msysBash"
}

$buildName = if ($Flavor -eq "ScrcpyEngine") { "scrcpy-engine" } else { "scaffold" }
$engineSwitch = if ($Flavor -eq "ScrcpyEngine") { "ON" } else { "OFF" }
$buildDir = Join-Path $sourceDir "build\$buildName"

function ConvertTo-MsysPath([string] $Path) {
    $normalized = $Path -replace "\\", "/"
    if ($normalized -match "^([A-Za-z]):(.*)$") {
        return "/" + $matches[1].ToLowerInvariant() + $matches[2]
    }

    return $normalized
}

$repoRootMsys = ConvertTo-MsysPath $repoRoot.Path
$sourceDirMsys = ConvertTo-MsysPath $sourceDir.Path
$buildDirMsys = ConvertTo-MsysPath $buildDir

& $msysBash -lc "set -e; export PATH=/mingw64/bin:/usr/bin:`$PATH; cd '$repoRootMsys'; cmake -S '$sourceDirMsys' -B '$buildDirMsys' -G 'MinGW Makefiles' -DCMAKE_BUILD_TYPE=Debug -DMIRRLY_NATIVE_WITH_SCRCPY_ENGINE=$engineSwitch; cmake --build '$buildDirMsys' --config Debug"
if ($LASTEXITCODE -ne 0) {
    throw "Native CMake build failed with exit code $LASTEXITCODE"
}

if ($Flavor -eq "Scaffold") {
    Copy-Item -LiteralPath (Join-Path $buildDir "Mirrly.Native.dll") -Destination (Join-Path (Split-Path $sourceDir) "Mirrly.Native.dll") -Force
    return
}

$bundleDir = Join-Path (Split-Path $sourceDir) "scrcpy-engine"
New-Item -ItemType Directory -Force -Path $bundleDir | Out-Null
Copy-Item -LiteralPath (Join-Path $buildDir "Mirrly.Native.dll") -Destination (Join-Path $bundleDir "Mirrly.Native.dll") -Force

$dllPathMsys = "$buildDirMsys/Mirrly.Native.dll"
$lddOutput = & $msysBash -lc "set -e; export PATH=/mingw64/bin:/usr/bin:`$PATH; ldd '$dllPathMsys'"
if ($LASTEXITCODE -ne 0) {
    throw "ldd failed with exit code $LASTEXITCODE"
}
$dependencyPaths = foreach ($line in $lddOutput) {
    if ($line -match "=>\s+(/mingw64/bin/[^\s]+\.dll)") {
        $matches[1]
    }
}

foreach ($dependencyPath in ($dependencyPaths | Sort-Object -Unique)) {
    $windowsPath = "C:\msys64" + ($dependencyPath -replace "/", "\")
    Copy-Item -LiteralPath $windowsPath -Destination $bundleDir -Force
}
