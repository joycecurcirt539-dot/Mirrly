param(
    [ValidateSet("Scaffold", "ScrcpyEngine")]
    [string] $Flavor = "Scaffold",
    [ValidateSet("Release", "Debug", "RelWithDebInfo")]
    [string] $Configuration = "Release",
    [string] $BuildRoot = "",
    [string] $OutputDir = "",
    [string] $Msys2Root = ""
)

$ErrorActionPreference = "Stop"

function Normalize-Msys2Candidate([string] $Path) {
    if ([string]::IsNullOrWhiteSpace($Path)) {
        return $null
    }

    $trimmed = $Path.Trim().Trim('"')
    if ([string]::IsNullOrWhiteSpace($trimmed)) {
        return $null
    }

    $full = [System.IO.Path]::GetFullPath($trimmed).TrimEnd('\', '/')
    foreach ($suffix in @("\usr\bin\bash.exe", "\usr\bin", "\mingw64\bin", "\mingw64")) {
        if ($full.EndsWith($suffix, [System.StringComparison]::OrdinalIgnoreCase)) {
            $full = $full.Substring(0, $full.Length - $suffix.Length)
            break
        }
    }

    return $full.TrimEnd('\', '/')
}

function Test-Msys2Root([string] $Candidate) {
    $normalized = Normalize-Msys2Candidate $Candidate
    if ([string]::IsNullOrWhiteSpace($normalized)) {
        return $false
    }

    $bashPath = Join-Path $normalized "usr\bin\bash.exe"
    $mingwPath = Join-Path $normalized "mingw64"
    return (Test-Path -LiteralPath $bashPath -PathType Leaf) -and
           (Test-Path -LiteralPath $mingwPath -PathType Container)
}

function Get-Msys2RegistryCandidates {
    $uninstallRoots = @(
        "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*",
        "HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*",
        "HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*"
    )

    foreach ($regPath in $uninstallRoots) {
        if (-not (Test-Path $regPath)) {
            continue
        }

        $entries = Get-ItemProperty -Path $regPath -ErrorAction SilentlyContinue |
            Where-Object { $_.DisplayName -like "*MSYS2*" -and -not [string]::IsNullOrWhiteSpace($_.InstallLocation) }
        foreach ($entry in $entries) {
            $entry.InstallLocation
        }
    }
}

function Resolve-Msys2Root([string] $ExplicitRoot) {
    if (-not [string]::IsNullOrWhiteSpace($ExplicitRoot)) {
        $normalizedExplicit = Normalize-Msys2Candidate $ExplicitRoot
        if (Test-Msys2Root $normalizedExplicit) {
            return $normalizedExplicit
        }

        throw "Specified -Msys2Root '$ExplicitRoot' does not contain a valid MSYS2 installation (expected usr\bin\bash.exe and mingw64)."
    }

    $candidates = [System.Collections.Generic.List[string]]::new()

    foreach ($envVar in @("MIRRLY_MSYS2_ROOT", "MSYS2_ROOT", "MSYS2_LOCATION", "MSYS2_HOME", "MSYS2_PATH")) {
        $val = [Environment]::GetEnvironmentVariable($envVar)
        if (-not [string]::IsNullOrWhiteSpace($val)) {
            $candidates.Add($val)
        }
    }

    foreach ($cmdName in @("bash.exe", "mingw32-make.exe")) {
        $cmds = Get-Command $cmdName -All -ErrorAction SilentlyContinue
        foreach ($cmd in $cmds) {
            if (-not [string]::IsNullOrWhiteSpace($cmd.Source)) {
                $candidates.Add($cmd.Source)
            }
        }
    }

    foreach ($regCandidate in (Get-Msys2RegistryCandidates)) {
        $candidates.Add($regCandidate)
    }

    foreach ($commonPath in @(
        "C:\msys64",
        "D:\msys64",
        "E:\msys64",
        (Join-Path $env:LOCALAPPDATA "msys64"),
        (Join-Path $env:USERPROFILE "msys64"),
        "C:\tools\msys64",
        (Join-Path $env:ProgramData "chocolatey\lib\msys2\tools\msys64")
    )) {
        if (-not [string]::IsNullOrWhiteSpace($commonPath)) {
            $candidates.Add($commonPath)
        }
    }

    $seen = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($candidate in $candidates) {
        $normalized = Normalize-Msys2Candidate $candidate
        if ([string]::IsNullOrWhiteSpace($normalized) -or -not $seen.Add($normalized)) {
            continue
        }

        if (Test-Msys2Root $normalized) {
            return $normalized
        }
    }

    throw "MSYS2 installation was not found. Install MSYS2 (with mingw64 toolchain) or pass -Msys2Root <path> / set MIRRLY_MSYS2_ROOT or MSYS2_ROOT."
}

function Resolve-MsysDependencyPath([string] $MsysRoot, [string] $MsysBash, [string] $MsysPosixPath) {
    $relativeWin = $MsysPosixPath.TrimStart('/') -replace '/', '\'
    $candidate = Join-Path $MsysRoot $relativeWin
    if (Test-Path -LiteralPath $candidate -PathType Leaf) {
        return $candidate
    }

    $cygOut = (& $MsysBash -lc "cygpath -w '$MsysPosixPath'" | Select-Object -First 1)
    if ($LASTEXITCODE -eq 0 -and -not [string]::IsNullOrWhiteSpace($cygOut)) {
        $trimmed = $cygOut.Trim()
        if (Test-Path -LiteralPath $trimmed -PathType Leaf) {
            return $trimmed
        }
    }

    throw "Failed to resolve MSYS2 dependency DLL '$MsysPosixPath' under '$MsysRoot'."
}

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..\..\..")
$sourceDir = Resolve-Path $PSScriptRoot
$msysRoot = Resolve-Msys2Root $Msys2Root
$msysBash = Join-Path $msysRoot "usr\bin\bash.exe"
Write-Host "Using MSYS2 root: $msysRoot"

$buildName = if ($Flavor -eq "ScrcpyEngine") { "scrcpy-engine" } else { "scaffold" }
$engineSwitch = if ($Flavor -eq "ScrcpyEngine") { "ON" } else { "OFF" }
$buildRootResolved = if ([string]::IsNullOrWhiteSpace($BuildRoot)) {
    Join-Path $sourceDir "build"
} else {
    $BuildRoot
}
$buildDir = Join-Path $buildRootResolved "$buildName-$($Configuration.ToLowerInvariant())"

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

& $msysBash -lc "set -e; export PATH=/mingw64/bin:/usr/bin:`$PATH; cd '$repoRootMsys'; cmake -S '$sourceDirMsys' -B '$buildDirMsys' -G 'MinGW Makefiles' -DCMAKE_BUILD_TYPE=$Configuration -DMIRRLY_NATIVE_WITH_SCRCPY_ENGINE=$engineSwitch; cmake --build '$buildDirMsys' --config $Configuration"
if ($LASTEXITCODE -ne 0) {
    throw "Native CMake build failed with exit code $LASTEXITCODE"
}

if ($Flavor -eq "Scaffold") {
    $targetDir = if ([string]::IsNullOrWhiteSpace($OutputDir)) {
        Split-Path $sourceDir
    } else {
        $OutputDir
    }
    New-Item -ItemType Directory -Force -Path $targetDir | Out-Null
    $targetDll = Join-Path $targetDir "Mirrly.Native.dll"
    Copy-Item -LiteralPath (Join-Path $buildDir "Mirrly.Native.dll") -Destination $targetDll -Force
    Write-Host "Built Mirrly.Native ($Flavor, $Configuration): $targetDll"
    return
}

$bundleDir = if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    Join-Path (Split-Path $sourceDir) "scrcpy-engine"
} else {
    $OutputDir
}
New-Item -ItemType Directory -Force -Path $bundleDir | Out-Null
$bundleDll = Join-Path $bundleDir "Mirrly.Native.dll"
Copy-Item -LiteralPath (Join-Path $buildDir "Mirrly.Native.dll") -Destination $bundleDll -Force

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
    $windowsPath = Resolve-MsysDependencyPath $msysRoot $msysBash $dependencyPath
    Copy-Item -LiteralPath $windowsPath -Destination $bundleDir -Force
}

Write-Host "Built Mirrly.Native ($Flavor, $Configuration): $bundleDll"
