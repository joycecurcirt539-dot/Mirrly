param(
    [ValidateSet("Release", "Debug")]
    [string] $Configuration = "Release",
    [switch] $SkipNative,
    [string] $Msys2Root = ""
)

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..\..")
$appProject = Join-Path $repoRoot "_dev\_app\Mirrly\Mirrly.csproj"
$testProject = Join-Path $repoRoot "_dev\_app\Mirrly.Tests\Mirrly.Tests.csproj"
$nativeBuildScript = Join-Path $repoRoot "_dev\_native\Mirrly.Native\build-native.ps1"

Write-Host "[1/4] Checking PowerShell script syntax..."
$psScripts = @()
$psScripts += Get-ChildItem -LiteralPath (Join-Path $repoRoot "_dev\scripts") -Filter "*.ps1" -File
$psScripts += Get-ChildItem -LiteralPath (Join-Path $repoRoot "_dev\_native\Mirrly.Native") -Filter "*.ps1" -File
foreach ($scriptFile in $psScripts) {
    $tokens = $null
    $parseErrors = $null
    [void][System.Management.Automation.Language.Parser]::ParseFile($scriptFile.FullName, [ref]$tokens, [ref]$parseErrors)
    if ($parseErrors.Count -gt 0) {
        $details = ($parseErrors | ForEach-Object { "$($_.Extent.StartLineNumber): $($_.Message)" }) -join "; "
        throw "PowerShell syntax error in '$($scriptFile.FullName)': $details"
    }
}
Write-Host "Checked $($psScripts.Count) PowerShell scripts (0 syntax errors)."

Write-Host "[2/4] Building Mirrly app ($Configuration, x64)..."
& dotnet build $appProject -c $Configuration -p:Platform=x64
if ($LASTEXITCODE -ne 0) {
    throw "dotnet build failed with exit code $LASTEXITCODE"
}

Write-Host "[3/4] Running Mirrly.Tests ($Configuration, x64)..."
& dotnet test $testProject -c $Configuration -p:Platform=x64 --verbosity normal
if ($LASTEXITCODE -ne 0) {
    throw "dotnet test failed with exit code $LASTEXITCODE"
}

if ($SkipNative) {
    Write-Host "[4/4] Native verification skipped (-SkipNative)."
    return
}

Write-Host "[4/4] Building Mirrly.Native (Scaffold + ScrcpyEngine, $Configuration)..."
$tempNativeRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("mirrly-test-all-native-" + [Guid]::NewGuid().ToString("N"))
$buildRoot = Join-Path $tempNativeRoot "build"
$scaffoldOut = Join-Path $tempNativeRoot "out-scaffold"
$engineOut = Join-Path $tempNativeRoot "out-scrcpy-engine"

try {
    foreach ($flavorSpec in @(
        @{ Flavor = "Scaffold"; Output = $scaffoldOut },
        @{ Flavor = "ScrcpyEngine"; Output = $engineOut }
    )) {
        $nativeArgs = @{
            Flavor        = $flavorSpec.Flavor
            Configuration = $Configuration
            BuildRoot     = $buildRoot
            OutputDir     = $flavorSpec.Output
        }
        if (-not [string]::IsNullOrWhiteSpace($Msys2Root)) {
            $nativeArgs["Msys2Root"] = $Msys2Root
        }

        & $nativeBuildScript @nativeArgs
        if ($LASTEXITCODE -ne 0) {
            throw "Native build ($($flavorSpec.Flavor)) failed with exit code $LASTEXITCODE"
        }

        $dllPath = Join-Path $flavorSpec.Output "Mirrly.Native.dll"
        if (-not (Test-Path -LiteralPath $dllPath -PathType Leaf)) {
            throw "Missing expected native output: $dllPath"
        }
    }
} finally {
    if (Test-Path -LiteralPath $tempNativeRoot) {
        Remove-Item -LiteralPath $tempNativeRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}

Write-Host "All automated checks passed ($Configuration)."
