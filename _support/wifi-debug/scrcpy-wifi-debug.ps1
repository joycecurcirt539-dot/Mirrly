param(
    [string]$RuntimeRoot,
    [ValidateSet("Auto", "Qr", "Code", "Reconnect")]
    [string]$Mode = "Auto",
    [string]$ConnectEndpoint,
    [switch]$SelfTest,
    [Parameter(ValueFromRemainingArguments = $true)]
    [string[]]$ScrcpyArgs
)

$ErrorActionPreference = "Stop"

$ScriptRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$SupportRoot = $ScriptRoot
if ($RuntimeRoot) {
    $RuntimeRoot = (Resolve-Path -LiteralPath $RuntimeRoot).Path
} else {
    $RuntimeRoot = Split-Path -Parent (Split-Path -Parent $ScriptRoot)
}

$BinRoot = Join-Path $RuntimeRoot "_bin\scrcpy"
$AdbPath = Join-Path $BinRoot "adb.exe"
$ScrcpyPath = Join-Path $BinRoot "scrcpy.exe"
$ConfigHelperPath = Join-Path $RuntimeRoot "_support\config\scrcpy-config.ps1"
$SessionHelperPath = Join-Path $RuntimeRoot "_support\launchers\scrcpy-session.ps1"
$QrJsPath = Join-Path $SupportRoot "qrcodejs\qrcode.min.js"
$StateRoot = Join-Path $SupportRoot "state"
$QrHtmlPath = Join-Path $StateRoot "scrcpy-wifi-debug-qr.html"
$LastDevicePath = Join-Path $StateRoot "last-device.json"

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

. $ConfigHelperPath
. $SessionHelperPath

function Write-Section {
    param([string]$Title)
    Write-Host ""
    Write-Host ("=== {0} ===" -f $Title) -ForegroundColor Cyan
}

function Invoke-AdbCapture {
    param([string[]]$Arguments)
    $output = & $AdbPath @Arguments 2>&1
    return ,$output
}

function Test-ScrcpyHasDeviceSelector {
    param([string[]]$Arguments)

    foreach ($arg in $Arguments) {
        if ($null -eq $arg) {
            continue
        }

        if ($arg -in @("-d", "-e", "-s", "--serial", "--select-usb", "--select-tcpip")) {
            return $true
        }

        if ($arg -like "--serial=*" -or $arg -like "--tcpip=*") {
            return $true
        }
    }

    return $false
}

function Get-AdbMdnsServices {
    $lines = Invoke-AdbCapture @("mdns", "services")
    $services = @()

    foreach ($line in $lines) {
        if ($line -match '^\s*(\S+)\s+(_adb(?:-tls-(?:pairing|connect))?\._tcp)\s+(\S+):(\d+)\s*$') {
            $services += [pscustomobject]@{
                Name     = $matches[1]
                Type     = $matches[2]
                Host     = $matches[3]
                Port     = [int]$matches[4]
                Endpoint = "{0}:{1}" -f $matches[3], $matches[4]
            }
        }
    }

    return $services
}

function Get-AdbDeviceSerials {
    $lines = Invoke-AdbCapture @("devices")
    $serials = @()

    foreach ($line in $lines) {
        if ($line -match '^(\S+)\s+device$') {
            $serials += $matches[1]
        }
    }

    return $serials
}

function Get-ConnectedNetworkSerials {
    $serials = As-Array (Get-AdbDeviceSerials)
    $tcpSerials = @($serials | Where-Object { $_ -match '^\d{1,3}(?:\.\d{1,3}){3}:\d+$' })
    if ($tcpSerials.Count -gt 0) {
        return $tcpSerials
    }

    $mdnsSerials = @($serials | Where-Object { $_ -like 'adb-*._adb-tls-connect._tcp' })
    return $mdnsSerials
}

function Get-LastDeviceState {
    if (-not (Test-Path -LiteralPath $LastDevicePath)) {
        return $null
    }

    try {
        $raw = Get-Content -LiteralPath $LastDevicePath -Raw -ErrorAction Stop
        if (-not $raw) {
            return $null
        }

        return $raw | ConvertFrom-Json -ErrorAction Stop
    }
    catch {
        Write-Host "Не удалось прочитать кэш последнего Wi-Fi устройства, игнорирую." -ForegroundColor Yellow
        return $null
    }
}

function Save-LastDeviceState {
    param(
        [string]$Endpoint,
        [string]$Serial
    )

    if (-not $Endpoint) {
        return
    }

    if (-not (Test-Path -LiteralPath $StateRoot)) {
        New-Item -ItemType Directory -Path $StateRoot | Out-Null
    }

    $payload = [pscustomobject]@{
        endpoint   = $Endpoint.Trim()
        serial     = if ($Serial) { $Serial.Trim() } else { $null }
        updated_at = (Get-Date).ToString("s")
    }

    $json = $payload | ConvertTo-Json -Depth 3
    [System.IO.File]::WriteAllText($LastDevicePath, $json, [System.Text.UTF8Encoding]::new($true))
}

function Try-CachedReconnect {
    $lastDevice = Get-LastDeviceState
    if (-not $lastDevice -or -not $lastDevice.endpoint) {
        return $false
    }

    Write-Host ("Пробую быстрый Wi-Fi reconnect к последнему устройству: {0}" -f $lastDevice.endpoint) -ForegroundColor Yellow
    $connectOutput = Invoke-AdbCapture @("connect", [string]$lastDevice.endpoint)
    foreach ($line in $connectOutput) {
        Write-Host $line
    }

    $connectedSerials = @(Get-ConnectedNetworkSerials)
    $cachedSerial = if ($lastDevice.serial) { [string]$lastDevice.serial } else { "" }
    $cachedEndpoint = [string]$lastDevice.endpoint
    $matchedSerial = @($connectedSerials | Where-Object { $_ -eq $cachedSerial -or $_ -eq $cachedEndpoint })
    if ($matchedSerial.Count -gt 0) {
        Start-ScrcpyProcess -Serial $matchedSerial[0]
        return $true
    }

    $successText = ($connectOutput -join "`n")
    if ($successText -match 'connected to|already connected to') {
        $refreshedSerials = @(Get-ConnectedNetworkSerials)
        $serialToLaunch = $null
        if ($cachedSerial) {
            $serialToLaunch = ($refreshedSerials | Where-Object { $_ -eq $cachedSerial } | Select-Object -First 1)
        }

        if (-not $serialToLaunch) {
            $serialToLaunch = ($refreshedSerials | Where-Object { $_ -eq $cachedEndpoint } | Select-Object -First 1)
        }

        if (-not $serialToLaunch -and $refreshedSerials.Count -eq 1) {
            $serialToLaunch = $refreshedSerials[0]
        }

        if ($serialToLaunch) {
            Start-ScrcpyProcess -Serial $serialToLaunch
            return $true
        }
    }

    Write-Host "Быстрый reconnect не сработал, перехожу к обычному поиску устройства." -ForegroundColor Yellow
    return $false
}

function As-Array {
    param($Items)

    if ($null -eq $Items) {
        return @()
    }

    return @($Items)
}

$script:ResolvedScrcpyArgs = @(As-Array $ScrcpyArgs | Where-Object { $null -ne $_ -and $_ -ne "" })
$script:WifiSettings = Get-ScrcpyProfileSettings -RuntimeRoot $RuntimeRoot -ProfileName "wifi"
$script:WifiProfileArgs = Convert-ScrcpySettingsToArgs -Settings $script:WifiSettings -UserArguments $script:ResolvedScrcpyArgs
$script:WifiReconnectLastDevice = Get-ScrcpySettingBool -Settings $script:WifiSettings -Name "reconnect_last_device" -Default $true
$script:WifiPreferConnectedDevice = Get-ScrcpySettingBool -Settings $script:WifiSettings -Name "prefer_connected_device" -Default $true
$script:WifiKeyboardMode = if ($script:WifiSettings.Contains("keyboard_mode")) { [string]$script:WifiSettings["keyboard_mode"] } else { "" }
$script:WifiShowImeWithHardKeyboard = Get-ScrcpySettingBool -Settings $script:WifiSettings -Name "show_ime_with_hard_keyboard" -Default $true

function Invoke-ScrcpyShortcut {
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

function Start-ScrcpyHotkeyLoop {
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
                    1 { Invoke-ScrcpyShortcut -Process $Process -Keys "%p" }
                    2 { Invoke-ScrcpyShortcut -Process $Process -Keys "%f" }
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

function Start-ScrcpyProcess {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Serial
    )

    $Serial = $Serial.Trim()

    if ($Serial -match '^\d{1,3}(?:\.\d{1,3}){3}:\d+$') {
        Save-LastDeviceState -Endpoint $Serial -Serial $Serial
    }

    Write-Host ("Использую устройство: {0}" -f $Serial) -ForegroundColor Green
    Write-Host "Запускаю scrcpy..." -ForegroundColor Green

    $arguments = @("--serial", $Serial) + $script:WifiProfileArgs + $script:ResolvedScrcpyArgs
    Start-ScrcpyManagedSession -ScrcpyPath $ScrcpyPath -AdbPath $AdbPath -KeyboardMode $script:WifiKeyboardMode -ShowImeWithHardKeyboard:$script:WifiShowImeWithHardKeyboard -RuntimeRoot $RuntimeRoot -ProfileName "wifi" -Arguments $arguments
}

function Start-ScrcpyDirect {
    $directSerial = $null
    for ($i = 0; $i -lt $script:ResolvedScrcpyArgs.Count; $i++) {
        $arg = $script:ResolvedScrcpyArgs[$i]
        if ($arg -eq "--serial" -and $i + 1 -lt $script:ResolvedScrcpyArgs.Count) {
            $directSerial = $script:ResolvedScrcpyArgs[$i + 1]
            break
        }

        if ($arg -like "--serial=*") {
            $directSerial = $arg.Substring("--serial=".Length)
            break
        }
    }

    if ($directSerial -and $directSerial -match '^\d{1,3}(?:\.\d{1,3}){3}:\d+$') {
        Save-LastDeviceState -Endpoint $directSerial -Serial $directSerial
    }

    Write-Host "Использую прямой запуск scrcpy с аргументами пользователя." -ForegroundColor Green
    $arguments = $script:WifiProfileArgs + $script:ResolvedScrcpyArgs
    Start-ScrcpyManagedSession -ScrcpyPath $ScrcpyPath -AdbPath $AdbPath -KeyboardMode $script:WifiKeyboardMode -ShowImeWithHardKeyboard:$script:WifiShowImeWithHardKeyboard -Arguments $arguments
}

function New-RandomToken {
    param([int]$Length)

    $chars = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789"
    $buffer = New-Object System.Text.StringBuilder

    for ($i = 0; $i -lt $Length; $i++) {
        [void]$buffer.Append($chars[(Get-Random -Minimum 0 -Maximum $chars.Length)])
    }

    return $buffer.ToString()
}

function Select-Service {
    param(
        [Parameter(Mandatory = $true)]
        [array]$Services,
        [Parameter(Mandatory = $true)]
        [string]$Prompt
    )

    $Services = As-Array $Services

    if ($Services.Count -eq 1) {
        return $Services[0]
    }

    Write-Host $Prompt -ForegroundColor Yellow
    for ($i = 0; $i -lt $Services.Count; $i++) {
        $service = $Services[$i]
        Write-Host ("[{0}] {1}  {2}  {3}" -f ($i + 1), $service.Name, $service.Type, $service.Endpoint)
    }

    while ($true) {
        $answer = Read-Host "Введите номер устройства"
        $index = 0
        if ([int]::TryParse($answer, [ref]$index)) {
            if ($index -ge 1 -and $index -le $Services.Count) {
                return $Services[$index - 1]
            }
        }
        Write-Host "Нужно ввести число из списка." -ForegroundColor Yellow
    }
}

function Select-Serial {
    param(
        [Parameter(Mandatory = $true)]
        [string[]]$Serials,
        [Parameter(Mandatory = $true)]
        [string]$Prompt
    )

    $Serials = As-Array $Serials

    if ($Serials.Count -eq 1) {
        return $Serials[0]
    }

    Write-Host $Prompt -ForegroundColor Yellow
    for ($i = 0; $i -lt $Serials.Count; $i++) {
        Write-Host ("[{0}] {1}" -f ($i + 1), $Serials[$i])
    }

    while ($true) {
        $answer = Read-Host "Введите номер устройства"
        $index = 0
        if ([int]::TryParse($answer, [ref]$index)) {
            if ($index -ge 1 -and $index -le $Serials.Count) {
                return $Serials[$index - 1]
            }
        }
        Write-Host "Нужно ввести число из списка." -ForegroundColor Yellow
    }
}

function Wait-ForMdnsService {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Type,
        [string]$PreferredName,
        [string]$PreferredHost,
        [int]$TimeoutSeconds = 60,
        [string]$Prompt
    )

    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)

    while ((Get-Date) -lt $deadline) {
        $services = @(Get-AdbMdnsServices | Where-Object { $_.Type -eq $Type })

        if ($PreferredName) {
            $matched = @($services | Where-Object { $_.Name -eq $PreferredName })
            if ($matched.Count -gt 0) {
                return $matched[0]
            }
        } elseif ($PreferredHost) {
            $matched = @($services | Where-Object { $_.Host -eq $PreferredHost })
            if ($matched.Count -eq 1) {
                return $matched[0]
            }
            if ($matched.Count -gt 1) {
                $selectionPrompt = if ($Prompt) { $Prompt } else { "Найдено несколько устройств на одном IP." }
                return Select-Service -Services $matched -Prompt $selectionPrompt
            }
        } else {
            if ($services.Count -eq 1) {
                return $services[0]
            }
            if ($services.Count -gt 1) {
                $selectionPrompt = if ($Prompt) { $Prompt } else { "Найдено несколько устройств." }
                return Select-Service -Services $services -Prompt $selectionPrompt
            }
        }

        Start-Sleep -Seconds 2
    }

    return $null
}

function Resolve-ConnectedSerial {
    param(
        [string[]]$Before,
        [string[]]$After,
        [Parameter(Mandatory = $true)]
        [pscustomobject]$ConnectService
    )

    $Before = As-Array $Before
    $After = As-Array $After

    $candidate = @($After | Where-Object { $_ -eq $ConnectService.Endpoint })
    if ($candidate.Count -gt 0) {
        return $candidate[0]
    }

    $mdnsSerial = "{0}.{1}" -f $ConnectService.Name, $ConnectService.Type
    $candidate = @($After | Where-Object { $_ -eq $mdnsSerial })
    if ($candidate.Count -gt 0) {
        return $candidate[0]
    }

    $newSerials = @($After | Where-Object { $_ -notin $Before })
    if ($newSerials.Count -eq 1) {
        return $newSerials[0]
    }

    $networkSerials = @($After | Where-Object { $_ -match ':\d+$' -or $_ -like 'adb-*._adb-tls-connect._tcp' })
    if ($networkSerials.Count -eq 1) {
        return $networkSerials[0]
    }

    if ($networkSerials.Count -gt 1) {
        return Select-Serial -Serials $networkSerials -Prompt "Найдено несколько сетевых устройств. Выберите, к какому запускать scrcpy:"
    }

    return $null
}

function Connect-AndLaunch {
    param(
        [Parameter(Mandatory = $true)]
        [pscustomobject]$ConnectService
    )

    $before = Get-AdbDeviceSerials

    Write-Section "Подключение к устройству"
    $connectOutput = Invoke-AdbCapture @("connect", $ConnectService.Endpoint)
    foreach ($line in $connectOutput) {
        Write-Host $line
    }

    $after = Get-AdbDeviceSerials
    $serial = Resolve-ConnectedSerial -Before $before -After $after -ConnectService $ConnectService
    if (-not $serial) {
        throw "Не удалось определить серийник подключённого устройства. Проверьте 'adb devices'."
    }

    Save-LastDeviceState -Endpoint $ConnectService.Endpoint -Serial $serial

    Start-ScrcpyProcess -Serial $serial
}

function Connect-EndpointAndLaunch {
    param([Parameter(Mandatory = $true)][string]$Endpoint)

    if ($Endpoint -notmatch '^([0-9.]+):(\d+)$') {
        throw "Endpoint должен быть в формате IP:порт."
    }

    $connectService = [pscustomobject]@{
        Name     = "manual-connect"
        Type     = "_adb-tls-connect._tcp"
        Host     = $matches[1]
        Port     = [int]$matches[2]
        Endpoint = $Endpoint
    }

    Connect-AndLaunch -ConnectService $connectService
}

function Ensure-Prerequisites {
    foreach ($path in @($AdbPath, $ScrcpyPath, $QrJsPath, $ConfigHelperPath, $SessionHelperPath)) {
        if (-not (Test-Path -LiteralPath $path)) {
            throw "Не найден обязательный файл: $path"
        }
    }

    if (-not (Test-Path -LiteralPath $StateRoot)) {
        New-Item -ItemType Directory -Path $StateRoot | Out-Null
    }

    [void](Invoke-AdbCapture @("start-server"))

    $mdnsCheck = Invoke-AdbCapture @("mdns", "check")
    if (($mdnsCheck -join "`n") -notmatch "mdns daemon version") {
        throw "ADB mDNS недоступен. Не получится автоматически искать устройство в сети."
    }
}

function Show-QrPage {
    param(
        [Parameter(Mandatory = $true)]
        [string]$ServiceName,
        [Parameter(Mandatory = $true)]
        [string]$Password,
        [switch]$SkipOpen
    )

    $payload = "WIFI:T:ADB;S:{0};P:{1};;" -f $ServiceName, $Password
    $payloadJson = $payload | ConvertTo-Json -Compress
    $serviceJson = $ServiceName | ConvertTo-Json -Compress
    $passwordJson = $Password | ConvertTo-Json -Compress

    $html = @"
<!doctype html>
<html lang="ru">
<head>
  <meta charset="utf-8">
  <title>scrcpy Wi-Fi Debug QR</title>
  <meta name="viewport" content="width=device-width, initial-scale=1">
  <style>
    :root {
      color-scheme: light;
      --bg: #eef4ff;
      --card: #ffffff;
      --ink: #16324f;
      --muted: #5b7088;
      --accent: #0f766e;
      --line: #d7e1f0;
    }
    * { box-sizing: border-box; }
    body {
      margin: 0;
      min-height: 100vh;
      display: grid;
      place-items: center;
      padding: 24px;
      font-family: "Segoe UI", Tahoma, sans-serif;
      background:
        radial-gradient(circle at top left, rgba(15,118,110,.14), transparent 34%),
        radial-gradient(circle at bottom right, rgba(59,130,246,.16), transparent 38%),
        var(--bg);
      color: var(--ink);
    }
    .card {
      width: min(100%, 860px);
      background: var(--card);
      border: 1px solid var(--line);
      border-radius: 24px;
      box-shadow: 0 20px 80px rgba(22,50,79,.12);
      display: grid;
      grid-template-columns: minmax(280px, 360px) 1fr;
      overflow: hidden;
    }
    .left, .right { padding: 28px; }
    .left {
      background: linear-gradient(160deg, rgba(15,118,110,.08), rgba(59,130,246,.08));
      display: grid;
      place-items: center;
      gap: 16px;
      border-right: 1px solid var(--line);
    }
    .right { display: grid; gap: 14px; align-content: center; }
    h1 {
      margin: 0;
      font-size: 30px;
      line-height: 1.1;
    }
    p {
      margin: 0;
      color: var(--muted);
      line-height: 1.5;
    }
    #qrcode {
      width: 320px;
      height: 320px;
      padding: 16px;
      background: #fff;
      border-radius: 24px;
      box-shadow: inset 0 0 0 1px rgba(22,50,79,.08);
    }
    #qrcode img {
      display: block;
      width: 100% !important;
      height: 100% !important;
      margin: 0 auto;
    }
    .meta {
      display: grid;
      gap: 10px;
      margin-top: 8px;
    }
    .meta div {
      padding: 12px 14px;
      border: 1px solid var(--line);
      border-radius: 14px;
      background: rgba(239,244,255,.65);
    }
    .label {
      display: block;
      margin-bottom: 4px;
      font-size: 12px;
      text-transform: uppercase;
      letter-spacing: .08em;
      color: var(--muted);
    }
    code {
      font-family: Consolas, "Courier New", monospace;
      font-size: 14px;
      word-break: break-all;
    }
    ol {
      margin: 4px 0 0 20px;
      padding: 0;
      color: var(--ink);
      line-height: 1.6;
    }
    .hint {
      margin-top: 6px;
      color: var(--accent);
      font-weight: 600;
    }
    @media (max-width: 760px) {
      .card { grid-template-columns: 1fr; }
      .left { border-right: 0; border-bottom: 1px solid var(--line); }
      #qrcode { width: min(100%, 320px); height: auto; aspect-ratio: 1; }
    }
  </style>
</head>
<body>
  <main class="card">
    <section class="left">
      <div id="qrcode"></div>
      <p>Откройте на телефоне <strong>Беспроводная отладка</strong> и отсканируйте этот QR-код.</p>
    </section>
    <section class="right">
      <h1>scrcpy Wi-Fi Debug</h1>
      <p>Этот QR-код совместим с механизмом Wi-Fi pairing Android. После сканирования скрипт сам найдёт сервис через mDNS, выполнит <code>adb pair</code>, затем подключит устройство и запустит <code>scrcpy</code>.</p>
      <ol>
        <li>Телефон и ПК должны быть в одной Wi-Fi сети.</li>
        <li>Включите на телефоне <strong>Параметры разработчика → Беспроводная отладка</strong>.</li>
        <li>Выберите <strong>Подключить устройство по QR-коду</strong> и наведите камеру.</li>
      </ol>
      <div class="meta">
        <div><span class="label">Имя сервиса</span><code id="service"></code></div>
        <div><span class="label">Пароль pairing</span><code id="password"></code></div>
      </div>
      <p class="hint">Строка QR остаётся локально на вашем ПК и не отправляется в интернет.</p>
    </section>
  </main>
  <script src="../qrcodejs/qrcode.min.js"></script>
  <script>
    const payload = $payloadJson;
    const serviceName = $serviceJson;
    const password = $passwordJson;

    new QRCode(document.getElementById("qrcode"), {
      text: payload,
      width: 320,
      height: 320,
      correctLevel: QRCode.CorrectLevel.M
    });

    document.getElementById("service").textContent = serviceName;
    document.getElementById("password").textContent = password;
  </script>
</body>
</html>
"@

    Set-Content -LiteralPath $QrHtmlPath -Value $html -Encoding UTF8
    if (-not $SkipOpen) {
        Start-Process -FilePath $QrHtmlPath | Out-Null
    }
}

function Run-QrMode {
    Write-Section "QR-режим"

    $serviceName = "studio-{0}" -f (New-RandomToken -Length 10)
    $password = New-RandomToken -Length 12

    Show-QrPage -ServiceName $serviceName -Password $password

    Write-Host "QR-код открыт в браузере." -ForegroundColor Green
    Write-Host "На телефоне откройте: Параметры разработчика -> Беспроводная отладка -> Подключить устройство по QR-коду." -ForegroundColor Yellow
    Write-Host "Ожидаю сервис pairing по сети..." -ForegroundColor Yellow

    $pairingService = Wait-ForMdnsService -Type "_adb-tls-pairing._tcp" -PreferredName $serviceName -TimeoutSeconds 120
    if (-not $pairingService) {
        throw "Не дождался QR pairing-сервиса. Проверьте, что телефон сканировал QR и находится в той же сети."
    }

    Write-Host ("Найден pairing-сервис: {0}" -f $pairingService.Endpoint) -ForegroundColor Green

    $pairOutput = Invoke-AdbCapture @("pair", $pairingService.Endpoint, $password)
    foreach ($line in $pairOutput) {
        Write-Host $line
    }

    if (($pairOutput -join "`n") -notmatch "Successfully paired") {
        throw "ADB не подтвердил успешное спаривание по QR."
    }

    Write-Host "Ожидаю основной debug-сервис устройства..." -ForegroundColor Yellow
    $connectService = Wait-ForMdnsService -Type "_adb-tls-connect._tcp" -PreferredHost $pairingService.Host -TimeoutSeconds 60 -Prompt "Найдено несколько debug-сервисов на устройстве. Выберите нужный:"
    if (-not $connectService) {
        throw "Не дождался debug-сервиса после QR pairing."
    }

    Connect-AndLaunch -ConnectService $connectService
}

function Run-CodeMode {
    Write-Section "Подключение по коду"
    Write-Host "На телефоне откройте: Параметры разработчика -> Беспроводная отладка -> Подключить устройство с помощью кода." -ForegroundColor Yellow
    Write-Host "Скрипт сам попытается найти IP и порт pairing-сервиса через mDNS." -ForegroundColor Yellow

    $pairingService = Wait-ForMdnsService -Type "_adb-tls-pairing._tcp" -TimeoutSeconds 90 -Prompt "Найдено несколько pairing-сервисов. Выберите нужный:"
    if (-not $pairingService) {
        $manualEndpoint = Read-Host "Автопоиск не нашёл устройство. Введите IP:порт с экрана телефона вручную"
        if (-not $manualEndpoint) {
            throw "Не указан IP:порт pairing-сервиса."
        }

        if ($manualEndpoint -notmatch '^([0-9.]+):(\d+)$') {
            throw "Формат должен быть таким: 192.168.1.10:37123"
        }

        $pairingService = [pscustomobject]@{
            Name     = "manual"
            Type     = "_adb-tls-pairing._tcp"
            Host     = $matches[1]
            Port     = [int]$matches[2]
            Endpoint = $manualEndpoint
        }
    }

    Write-Host ("Найден pairing-сервис: {0}" -f $pairingService.Endpoint) -ForegroundColor Green
    $pairCode = Read-Host "Введите 6-значный код с телефона"
    if (-not $pairCode) {
        throw "Код pairing не введён."
    }

    $pairOutput = Invoke-AdbCapture @("pair", $pairingService.Endpoint, $pairCode)
    foreach ($line in $pairOutput) {
        Write-Host $line
    }

    if (($pairOutput -join "`n") -notmatch "Successfully paired") {
        throw "ADB не подтвердил успешное спаривание."
    }

    Write-Host "Ожидаю основной debug-сервис устройства..." -ForegroundColor Yellow
    $connectService = Wait-ForMdnsService -Type "_adb-tls-connect._tcp" -PreferredHost $pairingService.Host -TimeoutSeconds 60 -Prompt "Найдено несколько debug-сервисов на устройстве. Выберите нужный:"
    if (-not $connectService) {
        throw "Не дождался debug-сервиса после pairing."
    }

    Connect-AndLaunch -ConnectService $connectService
}

function Try-AutoConnectExistingDevice {
    $connectedNetworkSerials = @(Get-ConnectedNetworkSerials)
    if ($connectedNetworkSerials.Count -gt 0) {
        if ($connectedNetworkSerials.Count -eq 1) {
            Write-Host ("Найдено уже подключённое по Wi-Fi устройство: {0}" -f $connectedNetworkSerials[0]) -ForegroundColor Green
            Start-ScrcpyProcess -Serial $connectedNetworkSerials[0]
            return $true
        }

        $serial = Select-Serial -Serials $connectedNetworkSerials -Prompt "Найдено несколько уже подключённых по Wi-Fi устройств. Выберите, что запускать:"
        if ($serial) {
            Start-ScrcpyProcess -Serial $serial
            return $true
        }
    }

    $connectServices = @(Get-AdbMdnsServices | Where-Object { $_.Type -eq "_adb-tls-connect._tcp" })
    if (-not $connectServices) {
        return $false
    }

    if ($connectServices.Count -eq 1) {
        Write-Host ("Найдено спаренное устройство в сети: {0}" -f $connectServices[0].Endpoint) -ForegroundColor Green
        Connect-AndLaunch -ConnectService $connectServices[0]
        return $true
    }

    $service = Select-Service -Services $connectServices -Prompt "Найдено несколько спаренных устройств в сети. Выберите, к какому подключаться:"
    if ($service) {
        Connect-AndLaunch -ConnectService $service
        return $true
    }

    return $false
}

Ensure-Prerequisites

Write-Section "scrcpy Wi-Fi Debug"
Write-Host "ADB: $AdbPath"
Write-Host "scrcpy: $ScrcpyPath"

if ($SelfTest) {
    [void](Get-AdbMdnsServices)
    [void](Get-AdbDeviceSerials)
    Show-QrPage -ServiceName "studio-SelfTest1" -Password "SelfTestPass1" -SkipOpen
    if (-not (Test-Path -LiteralPath $QrHtmlPath)) {
        throw "Self-test failed: QR HTML was not generated."
    }
    $mockService = [pscustomobject]@{
        Name     = "adb-a39ba329-ezs4VJ"
        Type     = "_adb-tls-connect._tcp"
        Endpoint = "192.168.31.170:42055"
    }
    $resolvedSerial = Resolve-ConnectedSerial `
        -Before @("a39ba329") `
        -After @("a39ba329", "192.168.31.170:42055", "adb-a39ba329-ezs4VJ._adb-tls-connect._tcp") `
        -ConnectService $mockService
    if ($resolvedSerial -ne "192.168.31.170:42055") {
        throw "Self-test failed: serial resolution returned '$resolvedSerial'."
    }
    $testArgs = @("--serial", "192.168.31.170:42055", "--pause-on-exit=if-error") + @(As-Array $null | Where-Object { $null -ne $_ -and $_ -ne "" })
    if ($testArgs.Count -ne 3) {
        throw "Self-test failed: argument cleanup returned unexpected count."
    }
    $networkSerials = @(
        "a39ba329",
        "192.168.31.170:42055",
        "adb-a39ba329-ezs4VJ._adb-tls-connect._tcp"
    )
    $preferredNetworkSerials = @($networkSerials | Where-Object { $_ -match '^\d{1,3}(?:\.\d{1,3}){3}:\d+$' })
    if ($preferredNetworkSerials.Count -ne 1 -or $preferredNetworkSerials[0] -ne "192.168.31.170:42055") {
        throw "Self-test failed: connected TCP/IP serial detection returned unexpected result."
    }
    $lastDeviceBackup = $null
    if (Test-Path -LiteralPath $LastDevicePath) {
        $lastDeviceBackup = Get-Content -LiteralPath $LastDevicePath -Raw
    }
    Save-LastDeviceState -Endpoint "192.168.31.170:42055" -Serial "192.168.31.170:42055"
    $lastDevice = Get-LastDeviceState
    if (-not $lastDevice -or $lastDevice.endpoint -ne "192.168.31.170:42055") {
        throw "Self-test failed: last device cache was not saved correctly."
    }
    if ($null -ne $lastDeviceBackup) {
        [System.IO.File]::WriteAllText($LastDevicePath, $lastDeviceBackup, [System.Text.UTF8Encoding]::new($true))
    } elseif (Test-Path -LiteralPath $LastDevicePath) {
        Remove-Item -LiteralPath $LastDevicePath -Force
    }
    Write-Host "Self-test OK" -ForegroundColor Green
    exit 0
}

if (Test-ScrcpyPassthroughArgs -Arguments $script:ResolvedScrcpyArgs) {
    $env:ADB = $AdbPath
    & $ScrcpyPath @script:ResolvedScrcpyArgs
    exit $LASTEXITCODE
}

if (Test-ScrcpyHasDeviceSelector -Arguments $script:ResolvedScrcpyArgs) {
    Start-ScrcpyDirect
    exit 0
}

if ($ConnectEndpoint) {
    Connect-EndpointAndLaunch -Endpoint $ConnectEndpoint
    exit 0
}

switch ($Mode) {
    "Qr" {
        Run-QrMode
        exit 0
    }
    "Code" {
        Run-CodeMode
        exit 0
    }
    "Reconnect" {
        if ($script:WifiPreferConnectedDevice -and (Try-AutoConnectExistingDevice)) {
            exit 0
        }

        if ($script:WifiReconnectLastDevice -and (Try-CachedReconnect)) {
            exit 0
        }

        if (-not $script:WifiPreferConnectedDevice -and (Try-AutoConnectExistingDevice)) {
            exit 0
        }

        throw "Не удалось выполнить быстрый Wi-Fi reconnect: нет уже доступного устройства и кэш последнего endpoint не сработал."
    }
    default {
        if ($script:WifiPreferConnectedDevice -and (Try-AutoConnectExistingDevice)) {
            exit 0
        }

        if ($script:WifiReconnectLastDevice -and (Try-CachedReconnect)) {
            exit 0
        }

        if (-not $script:WifiPreferConnectedDevice -and (Try-AutoConnectExistingDevice)) {
            exit 0
        }

        Write-Host ""
        Write-Host "[1] Подключение по QR-коду"
        Write-Host "[2] Подключение по коду из беспроводной отладки"

        while ($true) {
            $mode = Read-Host "Выберите режим"
            switch ($mode) {
                "1" {
                    Run-QrMode
                    break
                }
                "2" {
                    Run-CodeMode
                    break
                }
                default {
                    Write-Host "Введите 1 или 2." -ForegroundColor Yellow
                }
            }
        }
    }
}
