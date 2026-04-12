if (-not ("ScrcpyWindowTheme" -as [type])) {
    Add-Type -AssemblyName System.Windows.Forms

    Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;

public static class ScrcpyWindowTheme {
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int valueSize);

    public static bool SetDarkTitleBar(IntPtr hwnd) {
        if (hwnd == IntPtr.Zero) {
            return false;
        }

        int enabled = 1;
        int hr = DwmSetWindowAttribute(hwnd, 20, ref enabled, sizeof(int));
        if (hr == 0) {
            return true;
        }

        hr = DwmSetWindowAttribute(hwnd, 19, ref enabled, sizeof(int));
        return hr == 0;
    }
}
"@
}

if (-not ("HotkeyMessage" -as [type])) {
    Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;

[StructLayout(LayoutKind.Sequential)]
public struct HotkeyMessage {
    public IntPtr hwnd;
    public uint message;
    public IntPtr wParam;
    public IntPtr lParam;
    public uint time;
    public int ptX;
    public int ptY;
}

public static class ScrcpyHotkeys {
    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll")]
    public static extern bool PeekMessage(out HotkeyMessage msg, IntPtr hWnd, uint minFilter, uint maxFilter, uint removeMsg);

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    public const int WM_HOTKEY = 0x0312;
    public const uint PM_REMOVE = 0x0001;
    public const int SW_RESTORE = 9;
}
"@
}

function Test-ScrcpyPassthroughArgs {
    param([string[]]$Arguments)

    foreach ($arg in $Arguments) {
        if ($null -eq $arg) {
            continue
        }

        if ($arg -in @("-h", "--help", "-v", "--version")) {
            return $true
        }
    }

    return $false
}

function Get-ScrcpyManagedArgumentValue {
    param(
        [string[]]$Arguments,
        [string[]]$Names
    )

    $argsList = @($Arguments)
    for ($i = 0; $i -lt $argsList.Count; $i++) {
        $arg = $argsList[$i]
        if ([string]::IsNullOrWhiteSpace($arg)) {
            continue
        }

        foreach ($name in @($Names)) {
            if ([string]::IsNullOrWhiteSpace($name)) {
                continue
            }

            if ([string]::Equals($arg, $name, [System.StringComparison]::Ordinal)) {
                if ($i + 1 -lt $argsList.Count) {
                    return [string]$argsList[$i + 1]
                }
            }

            if (
                $name.StartsWith("--", [System.StringComparison]::Ordinal) -and
                $arg.StartsWith("$name=", [System.StringComparison]::Ordinal)
            ) {
                return $arg.Substring($name.Length + 1)
            }
        }
    }

    return $null
}

function Get-ScrcpyManagedDeviceSerials {
    param([string]$AdbPath)

    if (-not $AdbPath -or -not (Test-Path -LiteralPath $AdbPath)) {
        return @()
    }

    $output = & $AdbPath devices 2>&1
    $serials = @()
    foreach ($line in $output) {
        if ($line -match '^(\S+)\s+device$') {
            $serials += $matches[1]
        }
    }

    return @($serials)
}

function Resolve-ScrcpyManagedTargetSerial {
    param(
        [string]$AdbPath,
        [string[]]$Arguments
    )

    $explicitSerial = Get-ScrcpyManagedArgumentValue -Arguments $Arguments -Names @("-s", "--serial")
    if ($explicitSerial) {
        return $explicitSerial
    }

    $serials = Get-ScrcpyManagedDeviceSerials -AdbPath $AdbPath
    if ($serials.Count -eq 1) {
        return $serials[0]
    }

    $selectUsb = @($Arguments | Where-Object {
        [string]::Equals($_, "-d", [System.StringComparison]::Ordinal) -or
        [string]::Equals($_, "--select-usb", [System.StringComparison]::Ordinal)
    }).Count -gt 0
    if ($selectUsb) {
        $usbSerials = @($serials | Where-Object { $_ -notmatch '^\d{1,3}(?:\.\d{1,3}){3}:\d+$' -and $_ -notlike 'adb-*._adb-tls-connect._tcp' })
        if ($usbSerials.Count -eq 1) {
            return $usbSerials[0]
        }
    }

    $selectTcpip = @($Arguments | Where-Object {
        [string]::Equals($_, "-e", [System.StringComparison]::Ordinal) -or
        [string]::Equals($_, "--select-tcpip", [System.StringComparison]::Ordinal)
    }).Count -gt 0
    if ($selectTcpip) {
        $networkSerials = @($serials | Where-Object { $_ -match '^\d{1,3}(?:\.\d{1,3}){3}:\d+$' -or $_ -like 'adb-*._adb-tls-connect._tcp' })
        if ($networkSerials.Count -eq 1) {
            return $networkSerials[0]
        }
    }

    return $null
}

function Enable-ScrcpyManagedSoftKeyboardWithHardKeyboard {
    param(
        [string]$AdbPath,
        [string]$Serial
    )

    if (-not $AdbPath -or -not $Serial) {
        return $false
    }

    try {
        & $AdbPath -s $Serial shell settings put secure show_ime_with_hard_keyboard 1 | Out-Null
        return $true
    }
    catch {
        return $false
    }
}

function Get-MirrlyActiveSessionPath {
    param([string]$RuntimeRoot)

    if (-not $RuntimeRoot) {
        return $null
    }

    $stateRoot = Join-Path $RuntimeRoot "_support\wifi-debug\state"
    if (-not (Test-Path -LiteralPath $stateRoot)) {
        New-Item -ItemType Directory -Path $stateRoot | Out-Null
    }

    return Join-Path $stateRoot "active-session.json"
}

function Write-MirrlyActiveSession {
    param(
        [string]$RuntimeRoot,
        [string]$ProfileName,
        [string]$Serial,
        [Parameter(Mandatory = $true)]
        [System.Diagnostics.Process]$Process,
        [string[]]$Arguments
    )

    $sessionPath = Get-MirrlyActiveSessionPath -RuntimeRoot $RuntimeRoot
    if (-not $sessionPath) {
        return
    }

    try {
        $Process.Refresh()
        try {
            $startedAt = $Process.StartTime.ToUniversalTime().ToString("o")
        }
        catch {
            $startedAt = (Get-Date).ToUniversalTime().ToString("o")
        }

        $payload = [ordered]@{
            processId    = $Process.Id
            windowHandle = $Process.MainWindowHandle.ToInt64()
            serial       = if ($Serial) { $Serial } else { "" }
            profile      = if ($ProfileName) { $ProfileName } else { "standard" }
            startedAt    = $startedAt
            lastSeenAt   = (Get-Date).ToUniversalTime().ToString("o")
            arguments    = @($Arguments)
        }

        $json = $payload | ConvertTo-Json -Depth 4
        [System.IO.File]::WriteAllText($sessionPath, $json, [System.Text.UTF8Encoding]::new($true))
    }
    catch {
        Write-Host "Не удалось сохранить состояние активной сессии Mirrly." -ForegroundColor Yellow
    }
}

function Clear-MirrlyActiveSession {
    param(
        [string]$RuntimeRoot,
        [Parameter(Mandatory = $true)]
        [System.Diagnostics.Process]$Process
    )

    $sessionPath = Get-MirrlyActiveSessionPath -RuntimeRoot $RuntimeRoot
    if (-not $sessionPath -or -not (Test-Path -LiteralPath $sessionPath)) {
        return
    }

    try {
        $raw = Get-Content -LiteralPath $sessionPath -Raw -ErrorAction Stop
        $state = $raw | ConvertFrom-Json -ErrorAction Stop
        if ($state.processId -eq $Process.Id) {
            Remove-Item -LiteralPath $sessionPath -Force
        }
    }
    catch {
    }
}

function Invoke-ScrcpyManagedShortcut {
    param(
        [Parameter(Mandatory = $true)]
        [System.Diagnostics.Process]$Process,
        [Parameter(Mandatory = $true)]
        [string]$Keys
    )

    if ($Process.HasExited) {
        return
    }

    $Process.Refresh()
    $windowHandle = $Process.MainWindowHandle
    if ($windowHandle -eq 0) {
        return
    }

    if ([ScrcpyHotkeys]::IsIconic($windowHandle)) {
        [void][ScrcpyHotkeys]::ShowWindow($windowHandle, [ScrcpyHotkeys]::SW_RESTORE)
        Start-Sleep -Milliseconds 50
    }

    [void][ScrcpyHotkeys]::SetForegroundWindow($windowHandle)
    Start-Sleep -Milliseconds 50
    [System.Windows.Forms.SendKeys]::SendWait($Keys)
}

function Start-ScrcpyManagedHotkeyLoop {
    param(
        [Parameter(Mandatory = $true)]
        [System.Diagnostics.Process]$Process
    )

    $hotkeysRegistered = @()
    $hotkeyDescriptions = @()

    try {
        if ([ScrcpyHotkeys]::RegisterHotKey([IntPtr]::Zero, 1, 0, 0x79)) {
            $hotkeysRegistered += 1
            $hotkeyDescriptions += "F10 = экран вкл/выкл"
        } else {
            Write-Host "Не удалось зарегистрировать F10 для управления экраном." -ForegroundColor Yellow
        }

        if ([ScrcpyHotkeys]::RegisterHotKey([IntPtr]::Zero, 2, 0, 0x7A)) {
            $hotkeysRegistered += 2
            $hotkeyDescriptions += "F11 = полноэкранный режим"
        } else {
            Write-Host "Не удалось зарегистрировать F11 для полноэкранного режима." -ForegroundColor Yellow
        }

        if ($hotkeyDescriptions.Count -gt 0) {
            Write-Host ("Горячие клавиши: {0}." -f ($hotkeyDescriptions -join ", ")) -ForegroundColor Green
        }

        while (-not $Process.HasExited) {
            $message = New-Object HotkeyMessage

            while ([ScrcpyHotkeys]::PeekMessage([ref]$message, [IntPtr]::Zero, [ScrcpyHotkeys]::WM_HOTKEY, [ScrcpyHotkeys]::WM_HOTKEY, [ScrcpyHotkeys]::PM_REMOVE)) {
                switch ($message.wParam.ToInt32()) {
                    1 { Invoke-ScrcpyManagedShortcut -Process $Process -Keys "%p" }
                    2 { Invoke-ScrcpyManagedShortcut -Process $Process -Keys "%f" }
                }
            }

            Start-Sleep -Milliseconds 75
            $Process.Refresh()
        }
    }
    finally {
        foreach ($hotkeyId in $hotkeysRegistered) {
            [void][ScrcpyHotkeys]::UnregisterHotKey([IntPtr]::Zero, $hotkeyId)
        }
    }
}

function Start-ScrcpyManagedSession {
    param(
        [Parameter(Mandatory = $true)]
        [string]$ScrcpyPath,
        [string]$AdbPath,
        [string]$KeyboardMode,
        [bool]$ShowImeWithHardKeyboard,
        [string]$RuntimeRoot,
        [string]$ProfileName = "standard",
        [Parameter(Mandatory = $true)]
        [string[]]$Arguments
    )

    $cleanArgs = @($Arguments | Where-Object { $null -ne $_ -and $_ -ne "" })
    if ($AdbPath -and (Test-Path -LiteralPath $AdbPath)) {
        $env:ADB = $AdbPath
    }

    $targetSerial = Resolve-ScrcpyManagedTargetSerial -AdbPath $AdbPath -Arguments $cleanArgs
    if ($targetSerial) {
        Write-Host "Ожидание готовности устройства ($targetSerial)..." -ForegroundColor Yellow
        & $AdbPath -s $targetSerial wait-for-device
    }

    if ($KeyboardMode -and $KeyboardMode.Trim().ToLowerInvariant() -eq "uhid" -and $ShowImeWithHardKeyboard) {
        if ($targetSerial) {
            if (Enable-ScrcpyManagedSoftKeyboardWithHardKeyboard -AdbPath $AdbPath -Serial $targetSerial) {
                Write-Host "Для HID-клавиатуры включена экранная клавиатура Android." -ForegroundColor Green
            } else {
                Write-Host "Не удалось включить экранную клавиатуру Android для HID-режима." -ForegroundColor Yellow
            }
        } else {
            Write-Host "Не удалось заранее определить устройство для настройки экранной клавиатуры Android." -ForegroundColor Yellow
        }
    }

    $workingDirectory = Split-Path -Parent $ScrcpyPath
    $process = Start-Process -FilePath $ScrcpyPath -ArgumentList $cleanArgs -WorkingDirectory $workingDirectory -PassThru
    Write-MirrlyActiveSession -RuntimeRoot $RuntimeRoot -ProfileName $ProfileName -Serial $targetSerial -Process $process -Arguments $cleanArgs

    $deadline = (Get-Date).AddSeconds(15)
    $darkTitleApplied = $false
    while ((Get-Date) -lt $deadline -and -not $process.HasExited) {
        $process.Refresh()
        if ($process.MainWindowHandle -ne 0) {
            $darkTitleApplied = [ScrcpyWindowTheme]::SetDarkTitleBar($process.MainWindowHandle)
            Write-MirrlyActiveSession -RuntimeRoot $RuntimeRoot -ProfileName $ProfileName -Serial $targetSerial -Process $process -Arguments $cleanArgs
            break
        }

        Start-Sleep -Milliseconds 250
    }

    if ($darkTitleApplied) {
        Write-Host "Тёмный заголовок окна включён." -ForegroundColor Green
    } else {
        Write-Host "Не удалось принудительно затемнить заголовок окна, запускаю как есть." -ForegroundColor Yellow
    }

    $sessionExitCode = 1
    try {
        Start-ScrcpyManagedHotkeyLoop -Process $process
        $process.WaitForExit()
        $sessionExitCode = $process.ExitCode
    }
    finally {
        Clear-MirrlyActiveSession -RuntimeRoot $RuntimeRoot -Process $process
    }

    exit $sessionExitCode
}
