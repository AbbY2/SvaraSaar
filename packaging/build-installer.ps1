<#
.SYNOPSIS
Builds the SvaraSaar installer (SvaraSaar-<version>-setup-x64.exe) with Inno Setup from the portable folder that
build-portable.ps1 makes (it runs that first when the folder is missing). The installer needs no admin rights: it
installs for the current user into %LOCALAPPDATA%\Programs\SvaraSaar, adds a Start menu shortcut and an uninstaller.

Needs Inno Setup 6 (winget install JRSoftware.InnoSetup).

.EXAMPLE
.\packaging\build-installer.ps1 -Version 0.3.28
# -> artifacts\installer\SvaraSaar-0.3.28-setup-x64.exe (+ .sha256)
#>
param(
    [Parameter(Mandatory)] [ValidatePattern('^\d+\.\d+\.\d+$')] [string] $Version
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$portable = Join-Path $root "artifacts\portable\SvaraSaar-$Version-win-x64"
$out = Join-Path $root 'artifacts\installer'

if (-not (Test-Path (Join-Path $portable 'SvaraSaar.exe'))) {
    & (Join-Path $PSScriptRoot 'build-portable.ps1') -Version $Version
}

$iscc = @(
    (Get-Command iscc.exe -ErrorAction SilentlyContinue).Source,
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
) | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 is not installed: winget install JRSoftware.InnoSetup' }

New-Item -ItemType Directory -Force $out | Out-Null
$exe = Join-Path $out "SvaraSaar-$Version-setup-x64.exe"
if (Test-Path $exe) { Remove-Item $exe -Force }

Write-Host "Building the installer with $iscc..."
& $iscc /Q "/DAppVersion=$Version" "/DSourceDir=$portable" "/DOutputDir=$out" (Join-Path $PSScriptRoot 'installer\SvaraSaar.iss')
if ($LASTEXITCODE) { throw "Inno Setup failed ($LASTEXITCODE)" }

$hash = (Get-FileHash $exe -Algorithm SHA256).Hash
"$hash  $(Split-Path $exe -Leaf)" | Set-Content "$exe.sha256" -Encoding ascii
Write-Host "Installer: $exe ($([math]::Round((Get-Item $exe).Length / 1MB)) MB)"
Write-Host "SHA256:    $hash"
