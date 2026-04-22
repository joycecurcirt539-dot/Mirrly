param(
    [ValidateSet("quick", "full")]
    [string] $Matrix = "quick",
    [ValidateRange(15, 180)]
    [int] $HoldSeconds = 45,
    [switch] $Wait,
    [switch] $CloseOnDone,
    [string] $MirrlyExePath
)

$ErrorActionPreference = "Stop"

function Resolve-MirrlyExePath {
    param([string] $ExplicitPath)

    if (-not [string]::IsNullOrWhiteSpace($ExplicitPath)) {
        if (-not (Test-Path -LiteralPath $ExplicitPath)) {
            throw "Mirrly.exe not found: $ExplicitPath"
        }

        return (Resolve-Path -LiteralPath $ExplicitPath).Path
    }

    $candidates = @(
        (Join-Path $PSScriptRoot "..\\..\\_release\\Mirrly-Portable\\Mirrly.exe"),
        (Join-Path $PSScriptRoot "..\\_app\\Mirrly\\bin\\Release\\net10.0-windows10.0.26100.0\\win-x64\\publish\\Mirrly.exe"),
        (Join-Path $PSScriptRoot "..\\..\\Mirrly.exe")
    )

    foreach ($candidate in $candidates) {
        $resolved = [System.IO.Path]::GetFullPath($candidate)
        if (Test-Path -LiteralPath $resolved) {
            return $resolved
        }
    }

    throw "Mirrly.exe was not found. Build/update portable release first or pass -MirrlyExePath."
}

$mirrlyExe = Resolve-MirrlyExePath -ExplicitPath $MirrlyExePath
$argumentList = @(
    "--diagnostics-autostart",
    "--diagnostics-matrix", $Matrix,
    "--diagnostics-hold-seconds", $HoldSeconds.ToString()
)

if ($CloseOnDone) {
    $argumentList += "--diagnostics-close-on-complete"
}

Write-Host "Mirrly diagnostics launcher"
Write-Host "Exe: $mirrlyExe"
Write-Host "Matrix: $Matrix; HoldSeconds: $HoldSeconds"

$process = Start-Process -FilePath $mirrlyExe -ArgumentList $argumentList -PassThru

if ($Wait) {
    Wait-Process -Id $process.Id
}

