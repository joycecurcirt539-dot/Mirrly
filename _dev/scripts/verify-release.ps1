param(
    [Parameter(Mandatory = $true)]
    [string] $ArchivePath,
    [string] $ChecksumsPath = "",
    [string] $SignaturePath = "",
    [string] $ExecutablePath = "",
    [string] $Repo = "joycecurcirt539-dot/Mirrly",
    [switch] $RequireSignature,
    [switch] $SkipAttestation
)

$ErrorActionPreference = "Stop"

if (-not (Test-Path -LiteralPath $ArchivePath -PathType Leaf)) {
    throw "Release archive not found: $ArchivePath"
}

$resolvedArchive = (Resolve-Path -LiteralPath $ArchivePath).Path
$archiveDir = Split-Path -Parent $resolvedArchive
$archiveName = Split-Path -Leaf $resolvedArchive

if ([string]::IsNullOrWhiteSpace($ChecksumsPath)) {
    $ChecksumsPath = Join-Path $archiveDir "SHA256SUMS.txt"
}
if ([string]::IsNullOrWhiteSpace($SignaturePath)) {
    $SignaturePath = Join-Path (Split-Path -Parent $ChecksumsPath) "SHA256SUMS.txt.asc"
}

if (-not (Test-Path -LiteralPath $ChecksumsPath -PathType Leaf)) {
    throw "Checksums file not found: $ChecksumsPath"
}

$expectedHash = ""
foreach ($rawLine in (Get-Content -LiteralPath $ChecksumsPath -Encoding UTF8)) {
    $line = $rawLine.Trim()
    if ([string]::IsNullOrWhiteSpace($line)) {
        continue
    }

    if ($line -match "^([0-9a-fA-F]{64})\s+\*?(.+)$") {
        $candidateHash = $matches[1].ToLowerInvariant()
        $candidateName = $matches[2].Trim()
        if ($candidateName.Equals($archiveName, [System.StringComparison]::OrdinalIgnoreCase) -or
            (Split-Path -Leaf $candidateName).Equals($archiveName, [System.StringComparison]::OrdinalIgnoreCase)) {
            $expectedHash = $candidateHash
            break
        }
    }
}

if ([string]::IsNullOrWhiteSpace($expectedHash)) {
    throw "No SHA-256 entry for '$archiveName' found in '$ChecksumsPath'."
}

$actualHash = (Get-FileHash -LiteralPath $resolvedArchive -Algorithm SHA256).Hash.ToLowerInvariant()
if (-not $actualHash.Equals($expectedHash, [System.StringComparison]::OrdinalIgnoreCase)) {
    throw "SHA-256 integrity check failed for '$archiveName'. Expected $expectedHash, actual $actualHash."
}
$integrityStatus = "PASS"

$attestationStatus = "SKIPPED"
if (-not $SkipAttestation) {
    $ghCmd = Get-Command "gh" -ErrorAction SilentlyContinue
    if ($null -eq $ghCmd) {
        $attestationStatus = "UNAVAILABLE (gh CLI not found)"
    } else {
        $attOutput = & $ghCmd.Source attestation verify $resolvedArchive --repo $Repo 2>&1
        if ($LASTEXITCODE -eq 0) {
            $attestationStatus = "VERIFIED"
        } else {
            throw "GitHub build provenance attestation failed for '$resolvedArchive': $($attOutput -join '; ')"
        }
    }
}

$gpgExplicitlyProvided = $PSBoundParameters.ContainsKey("SignaturePath")
$gpgStatus = "ABSENT"
if (Test-Path -LiteralPath $SignaturePath -PathType Leaf) {
    $gpgCmd = Get-Command "gpg" -ErrorAction SilentlyContinue
    if ($null -eq $gpgCmd) {
        throw "GPG signature '$SignaturePath' is present, but gpg.exe was not found on PATH."
    }

    $gpgOutput = & $gpgCmd.Source --batch --verify $SignaturePath $ChecksumsPath 2>&1
    if ($LASTEXITCODE -eq 0) {
        $gpgStatus = "VERIFIED"
    } else {
        throw "GPG signature verification failed for '$SignaturePath': $($gpgOutput -join '; ')"
    }
} elseif ($gpgExplicitlyProvided) {
    throw "Specified GPG signature file not found: $SignaturePath"
}

if ([string]::IsNullOrWhiteSpace($ExecutablePath)) {
    $defaultExe = Join-Path $archiveDir "Mirrly-Portable\Mirrly.exe"
    if (Test-Path -LiteralPath $defaultExe -PathType Leaf) {
        $ExecutablePath = $defaultExe
    }
}

$authenticodeStatus = "NOT_CHECKED"
if (-not [string]::IsNullOrWhiteSpace($ExecutablePath)) {
    if (-not (Test-Path -LiteralPath $ExecutablePath -PathType Leaf)) {
        throw "Executable not found for Authenticode check: $ExecutablePath"
    }

    $sig = Get-AuthenticodeSignature -FilePath $ExecutablePath
    if ($sig.Status -eq [System.Management.Automation.SignatureStatus]::Valid) {
        $authenticodeStatus = "VALID ($($sig.SignerCertificate.Subject))"
    } elseif ($sig.Status -eq [System.Management.Automation.SignatureStatus]::NotSigned) {
        $authenticodeStatus = "NOT_SIGNED"
    } else {
        throw "Authenticode signature invalid for '$ExecutablePath': $($sig.Status) ($($sig.StatusMessage))"
    }
}

Write-Host "Release verification summary for ${archiveName}:"
Write-Host "  Integrity (SHA-256) : $integrityStatus ($actualHash)"
Write-Host "  Attestation (SLSA)  : $attestationStatus"
Write-Host "  GPG Signature       : $gpgStatus"
Write-Host "  Authenticode        : $authenticodeStatus"

$hasCryptographicProof =
    ($attestationStatus -eq "VERIFIED") -or
    ($gpgStatus -eq "VERIFIED") -or
    ($authenticodeStatus.StartsWith("VALID", [System.StringComparison]::Ordinal))

if ($RequireSignature -and -not $hasCryptographicProof) {
    throw "Cryptographic publisher verification failed (-RequireSignature): SHA256SUMS.txt alone does not prove publisher identity, and no valid GitHub attestation, GPG signature, or Authenticode signature was verified."
}
