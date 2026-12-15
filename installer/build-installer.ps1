<#
.SYNOPSIS
    Builds the ResSync installer (ResSync-Setup.exe) — the same file installs and updates ResSync.

.DESCRIPTION
    1. Publishes the app (self-contained, win-x64) unless -SkipPublish is given.
    2. Compiles installer\ResSync.iss with Inno Setup (installing it with Chocolatey when missing on CI).
    3. Writes ResSync-Setup.exe and ResSync-Setup.exe.sha256 to the output folder.

.EXAMPLE
    .\installer\build-installer.ps1
    .\installer\build-installer.ps1 -Version 2026.12.15.7 -SkipPublish -PublishDir C:\build\publish
#>
[CmdletBinding()]
param(
    # Four-part numeric version. Defaults to a local build number derived from the date.
    [string]$Version = (Get-Date -Format "yyyy.M.d.HHmm"),
    [string]$PublishDir,
    [string]$OutputDir,
    [switch]$SkipPublish
)

$ErrorActionPreference = 'Stop'

$root = Resolve-Path (Join-Path $PSScriptRoot '..')
if (-not $OutputDir)  { $OutputDir  = Join-Path $root 'artifacts' }
if (-not $PublishDir) { $PublishDir = Join-Path $OutputDir 'publish' }

New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null

# ── 1. Publish ────────────────────────────────────────────────────────────────
if (-not $SkipPublish) {
    Write-Host "Publishing ResSync $Version..." -ForegroundColor Cyan
    dotnet publish (Join-Path $root 'ResolutionManager\ResolutionManager.csproj') `
        -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false `
        "-p:Version=$Version" "-p:AssemblyVersion=$Version" "-p:FileVersion=$Version" `
        "-p:InformationalVersion=v$Version" `
        -o $PublishDir
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }
}

if (-not (Test-Path (Join-Path $PublishDir 'ResSync.exe'))) {
    throw "ResSync.exe not found in '$PublishDir'. Publish the app first (or drop -SkipPublish)."
}

# ── 2. Find (or install) Inno Setup 6.3+ ──────────────────────────────────────
# ISCC.exe carries no version resource, so the version cannot be checked up front: on CI the latest
# release is installed with Chocolatey, and an outdated local install fails to compile with a clear error.
function Find-Iscc {
    $candidates = @(
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
        "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
    )
    foreach ($path in $candidates) {
        if (Test-Path $path) { return $path }
    }
    return $null
}

if ($env:CI -and (Get-Command choco -ErrorAction SilentlyContinue)) {
    Write-Host 'Making sure the latest Inno Setup is installed (Chocolatey)...' -ForegroundColor Cyan
    choco upgrade innosetup -y --no-progress | Out-Host
}

$iscc = Find-Iscc
if (-not $iscc) {
    throw 'Inno Setup 6.3 or newer was not found. Install it from https://jrsoftware.org/isdl.php (or: winget install JRSoftware.InnoSetup) and run this script again.'
}

# ── 3. Compile the installer ─────────────────────────────────────────────────
Write-Host "Compiling installer with $iscc" -ForegroundColor Cyan
& $iscc "/DAppVersion=$Version" "/DSourceDir=$PublishDir" "/DOutputDir=$OutputDir" (Join-Path $PSScriptRoot 'ResSync.iss')
if ($LASTEXITCODE -ne 0) { throw "ISCC failed ($LASTEXITCODE)" }

$setup = Join-Path $OutputDir 'ResSync-Setup.exe'
$hash  = Get-FileHash -Algorithm SHA256 -Path $setup
"$($hash.Hash)  ResSync-Setup.exe" | Set-Content -Path "$setup.sha256" -Encoding ASCII

Write-Host "Installer ready: $setup" -ForegroundColor Green
Write-Host "SHA-256: $($hash.Hash)"
if ($env:GITHUB_OUTPUT) {
    "setup_path=$setup"          >> $env:GITHUB_OUTPUT
    "setup_sha_path=$setup.sha256" >> $env:GITHUB_OUTPUT
}
