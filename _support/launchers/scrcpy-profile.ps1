param(
    [string]$RuntimeRoot,
    [ValidateSet("standard", "hidden", "low-latency")]
    [string]$Profile = "standard",
    [Parameter(ValueFromRemainingArguments = $true)]
    [string[]]$ScrcpyArgs
)

$ErrorActionPreference = "Stop"

function Test-ScrcpyHasDeviceSelector {
    param([string[]]$Arguments)

    foreach ($arg in $Arguments) {
        if ($null -eq $arg) {
            continue
        }

        if (
            [string]::Equals($arg, "-d", [System.StringComparison]::Ordinal) -or
            [string]::Equals($arg, "-e", [System.StringComparison]::Ordinal) -or
            [string]::Equals($arg, "-s", [System.StringComparison]::Ordinal) -or
            [string]::Equals($arg, "--serial", [System.StringComparison]::Ordinal) -or
            [string]::Equals($arg, "--select-usb", [System.StringComparison]::Ordinal) -or
            [string]::Equals($arg, "--select-tcpip", [System.StringComparison]::Ordinal)
        ) {
            return $true
        }

        if (
            $arg.StartsWith("--serial=", [System.StringComparison]::Ordinal) -or
            $arg.StartsWith("--tcpip=", [System.StringComparison]::Ordinal)
        ) {
            return $true
        }
    }

    return $false
}

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
if ($RuntimeRoot) {
    $RuntimeRoot = (Resolve-Path -LiteralPath $RuntimeRoot).Path
} else {
    $RuntimeRoot = Split-Path -Parent (Split-Path -Parent $scriptDir)
}

$binRoot = Join-Path $RuntimeRoot "_bin\scrcpy"
$scrcpyPath = Join-Path $binRoot "scrcpy.exe"
$adbPath = Join-Path $binRoot "adb.exe"
$sessionHelperPath = Join-Path $scriptDir "scrcpy-session.ps1"
$configHelperPath = Join-Path $RuntimeRoot "_support\config\scrcpy-config.ps1"

foreach ($path in @($scrcpyPath, $adbPath, $sessionHelperPath, $configHelperPath)) {
    if (-not (Test-Path -LiteralPath $path)) {
        throw "Required file not found: $path"
    }
}

. $configHelperPath
. $sessionHelperPath

$extraArgs = @()
if ($ScrcpyArgs) {
    $extraArgs = @($ScrcpyArgs | Where-Object { $null -ne $_ -and $_ -ne "" })
}

if (Test-ScrcpyPassthroughArgs -Arguments $extraArgs) {
    $env:ADB = $adbPath
    & $scrcpyPath @extraArgs
    exit $LASTEXITCODE
}

$profileSettings = Get-ScrcpyProfileSettings -RuntimeRoot $RuntimeRoot -ProfileName $Profile
$profileArgs = Convert-ScrcpySettingsToArgs -Settings $profileSettings -UserArguments $extraArgs
$keyboardMode = if ($profileSettings.Contains("keyboard_mode")) { [string]$profileSettings["keyboard_mode"] } else { "" }
$showImeWithHardKeyboard = Get-ScrcpySettingBool -Settings $profileSettings -Name "show_ime_with_hard_keyboard" -Default $true

switch ($Profile) {
    "standard" {
        $launchArgs = $profileArgs + $extraArgs
    }
    "hidden" {
        $launchArgs = $profileArgs + $extraArgs
    }
    "low-latency" {
        $selectorArgs = @()
        if (
            -not (Test-ScrcpyHasDeviceSelector -Arguments $extraArgs) -and
            (Get-ScrcpySettingBool -Settings $profileSettings -Name "use_usb_by_default")
        ) {
            $selectorArgs = @("-d")
        }

        $launchArgs = $selectorArgs + $profileArgs + $extraArgs
    }
}

Start-ScrcpyManagedSession -ScrcpyPath $scrcpyPath -AdbPath $adbPath -KeyboardMode $keyboardMode -ShowImeWithHardKeyboard:$showImeWithHardKeyboard -RuntimeRoot $RuntimeRoot -ProfileName $Profile -Arguments $launchArgs
