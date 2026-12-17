param(
    [string] $RepoRoot = "",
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
    [string] $GpgKeyId = ""
)

$ErrorActionPreference = "Stop"

$ExpectedScrcpyVersion = "5.1"
$ExpectedArchiveSha256 = "C605B06A5875F54DCCEECC499DCEE0ECA0E3102ECFACF738660C12DBCBDC78D4"
$ExpectedServerSha256 = "7ADB82C9634E015DF3B34D7EEF44A2A0FDE4CD2A5D302A886E438E47F15C1739"
$RequiredScrcpyFiles = @(
    "adb.exe",
    "AdbWinApi.dll",
    "AdbWinUsbApi.dll",
    "scrcpy.png",
    "libusb-1.0.dll",
    "scrcpy-server"
)

if ([string]::IsNullOrWhiteSpace($RepoRoot)) {
    $resolvedRepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
} else {
    $resolvedRepoRoot = [System.IO.Path]::GetFullPath($RepoRoot)
}

$devRoot = Join-Path $resolvedRepoRoot "_dev"
$results = [System.Collections.Generic.List[object]]::new()

function Add-CheckResult([string] $Name, [ValidateSet("PASS", "SKIP", "FAIL")] [string] $Status, [string] $Detail) {
    $results.Add([PSCustomObject]@{
        Name   = $Name
        Status = $Status
        Detail = $Detail
    })
}

function Get-FileSha256Upper([string] $Path) {
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToUpperInvariant()
}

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

function Resolve-Msys2RootSafe([string] $ExplicitRoot) {
    if (-not [string]::IsNullOrWhiteSpace($ExplicitRoot)) {
        $normalizedExplicit = Normalize-Msys2Candidate $ExplicitRoot
        if (Test-Msys2Root $normalizedExplicit) {
            return @{ Root = $normalizedExplicit; Error = $null }
        }

        return @{
            Root  = $null
            Error = "Specified -Msys2Root '$ExplicitRoot' does not contain a valid MSYS2 installation (expected usr\bin\bash.exe and mingw64)."
        }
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
            return @{ Root = $normalized; Error = $null }
        }
    }

    return @{
        Root  = $null
        Error = "MSYS2 installation was not found. Install MSYS2 with mingw64 toolchain or pass -Msys2Root / set MIRRLY_MSYS2_ROOT."
    }
}

function Resolve-SignToolSafe {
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

    return $null
}

# 1. Repository project and support inputs
$requiredRepoFiles = @(
    @{ Label = "Mirrly.csproj"; Path = (Join-Path $devRoot "_app\Mirrly\Mirrly.csproj") },
    @{ Label = "mirrly-settings.ini"; Path = (Join-Path $devRoot "_support\config\mirrly-settings.ini") },
    @{ Label = "scrcpy-settings.ini"; Path = (Join-Path $devRoot "_support\config\scrcpy-settings.ini") },
    @{ Label = "run-visual-audio-matrix.ps1"; Path = (Join-Path $devRoot "scripts\run-visual-audio-matrix.ps1") }
)
$missingRepoFiles = foreach ($entry in $requiredRepoFiles) {
    if (-not (Test-Path -LiteralPath $entry.Path -PathType Leaf)) {
        "$($entry.Label) ($($entry.Path))"
    }
}
if ($missingRepoFiles) {
    Add-CheckResult "Repository inputs" "FAIL" ("Missing required repository files: " + ($missingRepoFiles -join "; "))
} else {
    Add-CheckResult "Repository inputs" "PASS" "All $($requiredRepoFiles.Count) project and support files present."
}

# 2. .NET 10 SDK
$dotnetCmd = Get-Command "dotnet" -ErrorAction SilentlyContinue
if ($null -eq $dotnetCmd) {
    Add-CheckResult ".NET 10 SDK" "FAIL" "'dotnet' command was not found on PATH."
} else {
    $sdkOutput = @(& $dotnetCmd.Source --list-sdks 2>&1)
    if ($LASTEXITCODE -ne 0) {
        Add-CheckResult ".NET 10 SDK" "FAIL" ("'dotnet --list-sdks' exited with code $LASTEXITCODE.")
    } else {
        $dotnet10Sdks = @($sdkOutput | ForEach-Object { $_.ToString().Trim() } | Where-Object { $_ -match '^10\.' })
        if ($dotnet10Sdks.Count -eq 0) {
            Add-CheckResult ".NET 10 SDK" "FAIL" ".NET 10 SDK (10.x) is required, but was not found in 'dotnet --list-sdks'."
        } else {
            Add-CheckResult ".NET 10 SDK" "PASS" ("Detected SDK(s): " + ($dotnet10Sdks -join "; "))
        }
    }
}

# 3. NuGet readiness
$assetsFile = Join-Path $devRoot "_app\Mirrly\obj\project.assets.json"
if ($NoRestore) {
    if (Test-Path -LiteralPath $assetsFile -PathType Leaf) {
        Add-CheckResult "NuGet readiness" "PASS" "project.assets.json present for -NoRestore ($assetsFile)."
    } else {
        Add-CheckResult "NuGet readiness" "FAIL" "-NoRestore was specified, but project.assets.json is missing: $assetsFile"
    }
} elseif ($null -eq $dotnetCmd) {
    Add-CheckResult "NuGet readiness" "FAIL" "Cannot verify NuGet sources because 'dotnet' CLI is unavailable."
} else {
    $sourceLines = @(& $dotnetCmd.Source nuget list source --format short 2>&1)
    if ($LASTEXITCODE -ne 0) {
        Add-CheckResult "NuGet readiness" "FAIL" ("'dotnet nuget list source' failed with exit code $LASTEXITCODE.")
    } else {
        $enabledSources = @($sourceLines | ForEach-Object { $_.ToString().Trim() } | Where-Object { $_ -match '^E[M\s]*\s+\S+' })
        if ($enabledSources.Count -gt 0) {
            Add-CheckResult "NuGet readiness" "PASS" ("Restore enabled with $($enabledSources.Count) active NuGet source(s).")
        } elseif (Test-Path -LiteralPath $assetsFile -PathType Leaf) {
            Add-CheckResult "NuGet readiness" "PASS" "No enabled NuGet sources configured, but cached project.assets.json is present."
        } else {
            Add-CheckResult "NuGet readiness" "FAIL" "No enabled NuGet sources found and project.assets.json is absent."
        }
    }
}

# 4. Native engine / MSYS2 / native libraries
$nativeDir = Join-Path $devRoot "_native\Mirrly.Native"
$nativeBundleDir = Join-Path $devRoot "_native\scrcpy-engine"
if ($SkipNativeRebuild) {
    $bundleDll = Join-Path $nativeBundleDir "Mirrly.Native.dll"
    $missingBundleItems = [System.Collections.Generic.List[string]]::new()
    if (-not (Test-Path -LiteralPath $bundleDll -PathType Leaf) -or (Get-Item -LiteralPath $bundleDll).Length -le 0) {
        $missingBundleItems.Add("Mirrly.Native.dll")
    }
    if (Test-Path -LiteralPath $nativeBundleDir -PathType Container) {
        foreach ($pattern in @("SDL3.dll", "avcodec-*.dll", "avformat-*.dll", "avutil-*.dll", "swscale-*.dll")) {
            $match = Get-ChildItem -LiteralPath $nativeBundleDir -Filter $pattern -File -ErrorAction SilentlyContinue | Select-Object -First 1
            if ($null -eq $match) {
                $missingBundleItems.Add($pattern)
            }
        }
    } elseif (-not $missingBundleItems.Contains("Mirrly.Native.dll")) {
        $missingBundleItems.Add($nativeBundleDir)
    }

    if ($missingBundleItems.Count -gt 0) {
        Add-CheckResult "Native engine" "FAIL" ("-SkipNativeRebuild requested, but native bundle is incomplete in '$nativeBundleDir': missing " + ($missingBundleItems -join ", "))
    } else {
        Add-CheckResult "Native engine" "PASS" "Prebuilt native engine bundle verified in $nativeBundleDir."
    }
} else {
    $nativePrereqErrors = [System.Collections.Generic.List[string]]::new()
    foreach ($nativeReq in @(
        @{ Label = "build-native.ps1"; Path = (Join-Path $nativeDir "build-native.ps1"); Type = "Leaf" },
        @{ Label = "CMakeLists.txt"; Path = (Join-Path $nativeDir "CMakeLists.txt"); Type = "Leaf" },
        @{ Label = "third_party/scrcpy sources"; Path = (Join-Path $devRoot "third_party\scrcpy\app\src"); Type = "Container" }
    )) {
        if (-not (Test-Path -LiteralPath $nativeReq.Path -PathType $nativeReq.Type)) {
            $nativePrereqErrors.Add("missing $($nativeReq.Label) ($($nativeReq.Path))")
        }
    }

    $msysResolution = Resolve-Msys2RootSafe $Msys2Root
    if ($null -ne $msysResolution.Error) {
        $nativePrereqErrors.Add($msysResolution.Error)
    } else {
        $msysRootResolved = $msysResolution.Root
        $msysBash = Join-Path $msysRootResolved "usr\bin\bash.exe"
        $probeScript = 'export PATH=/mingw64/bin:/usr/bin:$PATH; for t in gcc cmake mingw32-make pkg-config ldd; do if command -v "$t" >/dev/null 2>&1; then echo "TOOL_OK:$t"; else echo "TOOL_MISSING:$t"; fi; done; if command -v pkg-config >/dev/null 2>&1; then for p in libavcodec libavformat libavutil libswscale sdl3; do if pkg-config --exists "$p" 2>/dev/null; then echo "PKG_OK:$p"; else echo "PKG_MISSING:$p"; fi; done; else for p in libavcodec libavformat libavutil libswscale sdl3; do echo "PKG_MISSING:$p"; done; fi'
        $probeOutput = @(& $msysBash -lc $probeScript 2>&1)
        $probeExit = $LASTEXITCODE

        $missingTools = [System.Collections.Generic.List[string]]::new()
        $missingPkgs = [System.Collections.Generic.List[string]]::new()
        foreach ($line in $probeOutput) {
            $text = $line.ToString().Trim()
            if ($text.StartsWith("TOOL_MISSING:")) {
                $missingTools.Add($text.Substring("TOOL_MISSING:".Length))
            } elseif ($text.StartsWith("PKG_MISSING:")) {
                $missingPkgs.Add($text.Substring("PKG_MISSING:".Length))
            }
        }

        if ($probeExit -ne 0) {
            $nativePrereqErrors.Add("MSYS2 toolchain probe failed with exit code $probeExit under '$msysRootResolved'")
        }
        if ($missingTools.Count -gt 0) {
            $nativePrereqErrors.Add("missing MSYS2 mingw64 tool(s): " + ($missingTools -join ", "))
        }
        if ($missingPkgs.Count -gt 0) {
            $nativePrereqErrors.Add("missing MSYS2 pkg-config library/libraries: " + ($missingPkgs -join ", "))
        }
    }

    if ($nativePrereqErrors.Count -gt 0) {
        Add-CheckResult "Native engine toolchain" "FAIL" ($nativePrereqErrors -join "; ")
    } else {
        Add-CheckResult "Native engine toolchain" "PASS" "MSYS2 ($($msysResolution.Root)) with gcc, cmake, mingw32-make, pkg-config, ldd, FFmpeg (avcodec/avformat/avutil/swscale), and SDL3 ready."
    }
}

# 5. ADB and scrcpy-server runtime inputs
$scrcpySourceDir = Join-Path $devRoot "_bin\scrcpy"
$missingScrcpy = [System.Collections.Generic.List[string]]::new()
foreach ($fileName in $RequiredScrcpyFiles) {
    $filePath = Join-Path $scrcpySourceDir $fileName
    if (-not (Test-Path -LiteralPath $filePath -PathType Leaf)) {
        $missingScrcpy.Add($fileName)
    }
}
$serverHashOk = $false
$serverHashNote = ""
$serverPath = Join-Path $scrcpySourceDir "scrcpy-server"
if (Test-Path -LiteralPath $serverPath -PathType Leaf) {
    $actualServerHash = Get-FileSha256Upper $serverPath
    if ([string]::Equals($actualServerHash, $ExpectedServerSha256, [System.StringComparison]::OrdinalIgnoreCase)) {
        $serverHashOk = $true
    } else {
        $serverHashNote = "scrcpy-server SHA-256 mismatch (expected $ExpectedServerSha256, got $actualServerHash)"
    }
}

if ($missingScrcpy.Count -eq 0 -and $serverHashOk) {
    Add-CheckResult "ADB & scrcpy runtime" "PASS" "All $($RequiredScrcpyFiles.Count) runtime files and scrcpy-server SHA-256 verified in $scrcpySourceDir."
} elseif ($SkipRuntimeBootstrap) {
    $issues = [System.Collections.Generic.List[string]]::new()
    if ($missingScrcpy.Count -gt 0) {
        $issues.Add("missing files in '$scrcpySourceDir': " + ($missingScrcpy -join ", "))
    }
    if (-not [string]::IsNullOrWhiteSpace($serverHashNote)) {
        $issues.Add($serverHashNote)
    }
    Add-CheckResult "ADB & scrcpy runtime" "FAIL" ("-SkipRuntimeBootstrap specified, but runtime inputs are not ready: " + ($issues -join "; "))
} else {
    $bootstrapScript = Join-Path $devRoot "scripts\bootstrap-runtime-inputs.ps1"
    if (-not (Test-Path -LiteralPath $bootstrapScript -PathType Leaf)) {
        Add-CheckResult "ADB & scrcpy runtime" "FAIL" "Runtime files are incomplete and bootstrap script is missing: $bootstrapScript"
    } elseif (-not [string]::IsNullOrWhiteSpace($ScrcpyArchivePath)) {
        if (-not (Test-Path -LiteralPath $ScrcpyArchivePath -PathType Leaf)) {
            Add-CheckResult "ADB & scrcpy runtime" "FAIL" "Specified -ScrcpyArchivePath does not exist: $ScrcpyArchivePath"
        } else {
            $archiveHash = Get-FileSha256Upper $ScrcpyArchivePath
            if (-not [string]::Equals($archiveHash, $ExpectedArchiveSha256, [System.StringComparison]::OrdinalIgnoreCase)) {
                Add-CheckResult "ADB & scrcpy runtime" "FAIL" "SHA-256 mismatch for -ScrcpyArchivePath '$ScrcpyArchivePath'. Expected $ExpectedArchiveSha256, got $archiveHash."
            } else {
                Add-CheckResult "ADB & scrcpy runtime" "PASS" "Offline archive verified (SHA-256 matched) for runtime bootstrap: $ScrcpyArchivePath"
            }
        }
    } else {
        $cachedArchive = Join-Path $resolvedRepoRoot "_tmp\bootstrap-cache\scrcpy-win64-v$ExpectedScrcpyVersion.zip"
        if ((Test-Path -LiteralPath $cachedArchive -PathType Leaf) -and
            [string]::Equals((Get-FileSha256Upper $cachedArchive), $ExpectedArchiveSha256, [System.StringComparison]::OrdinalIgnoreCase)) {
            Add-CheckResult "ADB & scrcpy runtime" "PASS" "Verified cached scrcpy v$ExpectedScrcpyVersion archive ready for bootstrap ($cachedArchive)."
        } else {
            Add-CheckResult "ADB & scrcpy runtime" "PASS" "bootstrap-runtime-inputs.ps1 ready to download and verify scrcpy v$ExpectedScrcpyVersion into $scrcpySourceDir."
        }
    }
}

# 6. Optional signing prerequisites (Authenticode & GPG)
if ([string]::IsNullOrWhiteSpace($SignCertPath) -and [string]::IsNullOrWhiteSpace($SignCertThumbprint)) {
    Add-CheckResult "Authenticode signing" "SKIP" "Not requested."
} else {
    $authErrors = [System.Collections.Generic.List[string]]::new()
    $signTool = Resolve-SignToolSafe
    if ([string]::IsNullOrWhiteSpace($signTool)) {
        $authErrors.Add("signtool.exe not found on PATH or under Windows Kits 10 x64")
    }
    if (-not [string]::IsNullOrWhiteSpace($SignCertPath) -and -not (Test-Path -LiteralPath $SignCertPath -PathType Leaf)) {
        $authErrors.Add("signing PFX file not found: $SignCertPath")
    }

    if ($authErrors.Count -gt 0) {
        Add-CheckResult "Authenticode signing" "FAIL" ($authErrors -join "; ")
    } else {
        Add-CheckResult "Authenticode signing" "PASS" "signtool.exe ready ($signTool)."
    }
}

$effectiveGpgKey = if (-not [string]::IsNullOrWhiteSpace($GpgKeyId)) {
    $GpgKeyId.Trim()
} elseif (-not [string]::IsNullOrWhiteSpace($env:MIRRLY_GPG_KEY_ID)) {
    $env:MIRRLY_GPG_KEY_ID.Trim()
} else {
    ""
}
if ([string]::IsNullOrWhiteSpace($effectiveGpgKey)) {
    Add-CheckResult "GPG signing" "SKIP" "Not requested."
} else {
    $gpgCmd = Get-Command "gpg" -ErrorAction SilentlyContinue
    if ($null -eq $gpgCmd) {
        Add-CheckResult "GPG signing" "FAIL" "GPG signing requested for '$effectiveGpgKey', but 'gpg' was not found on PATH."
    } else {
        & $gpgCmd.Source --batch --list-secret-keys $effectiveGpgKey *> $null
        if ($LASTEXITCODE -ne 0) {
            Add-CheckResult "GPG signing" "FAIL" "Secret GPG key '$effectiveGpgKey' was not found in keyring."
        } else {
            Add-CheckResult "GPG signing" "PASS" "Secret GPG key '$effectiveGpgKey' ready."
        }
    }
}

Write-Host "Mirrly release preflight ($Configuration, $Platform):"
foreach ($item in $results) {
    Write-Host ("  [{0}] {1}: {2}" -f $item.Status, $item.Name, $item.Detail)
}

$failed = @($results | Where-Object { $_.Status -eq "FAIL" })
if ($failed.Count -gt 0) {
    $summary = ($failed | ForEach-Object { "$($_.Name): $($_.Detail)" }) -join " | "
    throw "Release preflight failed ($($failed.Count) check(s)): $summary"
}

$global:LASTEXITCODE = 0
Write-Host "Release preflight passed."
