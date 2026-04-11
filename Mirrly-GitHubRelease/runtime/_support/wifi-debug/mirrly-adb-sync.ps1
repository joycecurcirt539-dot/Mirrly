param(
    [string]$RuntimeRoot,
    [string]$Endpoint,
    [int]$WaitSeconds = 8
)

$ErrorActionPreference = "SilentlyContinue"

if (-not $RuntimeRoot) {
    $RuntimeRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
}

$AdbPath = Join-Path $RuntimeRoot "_bin\scrcpy\adb.exe"
$StateRoot = Join-Path $RuntimeRoot "_support\wifi-debug\state"
$LastDevicePath = Join-Path $StateRoot "last-device.json"

if (-not (Test-Path -LiteralPath $AdbPath)) {
    exit 2
}

function Invoke-Adb {
    param([string[]]$Arguments)
    return ,(& $AdbPath @Arguments 2>&1)
}

function Get-NetworkDevices {
    $lines = Invoke-Adb @("devices", "-l")
    $devices = @()

    foreach ($line in $lines) {
        if ($line -match '^(\S+)\s+device\b') {
            $serial = $matches[1]
            if ($serial -match ':\d+$' -or $serial -like 'adb-*._adb-tls-connect._tcp') {
                $devices += $serial
            }
        }
    }

    return $devices
}

function Get-MdnsConnectEndpoints {
    $lines = Invoke-Adb @("mdns", "services")
    $endpoints = @()

    foreach ($line in $lines) {
        if ($line -match '^\s*\S+\s+_adb-tls-connect\._tcp\s+(\S+):(\d+)\s*$') {
            $endpoints += ("{0}:{1}" -f $matches[1], $matches[2])
        }
    }

    return $endpoints
}

function Get-LastEndpoint {
    if (-not (Test-Path -LiteralPath $LastDevicePath)) {
        return $null
    }

    try {
        $raw = Get-Content -LiteralPath $LastDevicePath -Raw
        $state = $raw | ConvertFrom-Json -ErrorAction Stop
        if ($state.endpoint) {
            return [string]$state.endpoint
        }
    }
    catch {
        return $null
    }

    return $null
}

function Save-LastDevice {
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
        serial     = if ($Serial) { $Serial.Trim() } else { $Endpoint.Trim() }
        updated_at = (Get-Date).ToString("s")
    }

    $json = $payload | ConvertTo-Json -Depth 3
    [System.IO.File]::WriteAllText($LastDevicePath, $json, [System.Text.UTF8Encoding]::new($true))
}

function Try-ConnectEndpoint {
    param([string]$Endpoint)

    if (-not $Endpoint) {
        return $false
    }

    [void](Invoke-Adb @("connect", $Endpoint))
    Start-Sleep -Milliseconds 500
    $devices = @(Get-NetworkDevices)
    if ($devices.Count -gt 0) {
        $serial = ($devices | Where-Object { $_ -eq $Endpoint } | Select-Object -First 1)
        if (-not $serial) {
            $serial = $devices[0]
        }

        Save-LastDevice -Endpoint $Endpoint -Serial $serial
        return $true
    }

    return $false
}

[void](Invoke-Adb @("start-server"))

$deadline = (Get-Date).AddSeconds([Math]::Max(1, $WaitSeconds))
$lastEndpoint = Get-LastEndpoint

while ((Get-Date) -lt $deadline) {
    $devices = @(Get-NetworkDevices)
    if ($devices.Count -gt 0) {
        if ($lastEndpoint) {
            Save-LastDevice -Endpoint $lastEndpoint -Serial $devices[0]
        }

        exit 0
    }

    $targets = @()
    if ($Endpoint) {
        $targets += $Endpoint
    }

    if ($lastEndpoint) {
        $targets += $lastEndpoint
    }

    $targets += @(Get-MdnsConnectEndpoints)
    $targets = @($targets | Where-Object { $_ } | Select-Object -Unique)

    foreach ($target in $targets) {
        if (Try-ConnectEndpoint -Endpoint $target) {
            exit 0
        }
    }

    Start-Sleep -Seconds 1
}

exit 1
