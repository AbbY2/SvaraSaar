<#
.SYNOPSIS
Writes the winget manifests for a published GitHub release's installer (SvaraSaar-<version>-setup-x64.exe), in the
folder layout winget-pkgs expects, and validates them. The SHA-256 and date come from the release itself, so run this
after the Release workflow has published the version.

.EXAMPLE
.\packaging\build-winget.ps1 -Version 0.3.31
# -> artifacts\winget\manifests\a\AbbY2\SvaraSaar\0.3.31\ (3 files)
#>
param(
    [Parameter(Mandatory)] [ValidatePattern('^\d+\.\d+\.\d+$')] [string] $Version
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$release = Invoke-RestMethod "https://api.github.com/repos/AbbY2/SvaraSaar/releases/tags/v$Version" -Headers @{ 'User-Agent' = 'SvaraSaar-packaging' }
$setupName = "SvaraSaar-$Version-setup-x64.exe"
$sumAsset = $release.assets | Where-Object name -eq "$setupName.sha256"
if (-not $sumAsset) { throw "Release v$Version has no $setupName.sha256" }
$sum = ((Invoke-RestMethod $sumAsset.browser_download_url -Headers @{ 'User-Agent' = 'SvaraSaar-packaging' }) -split '\s+')[0].ToUpperInvariant()
if ($sum -notmatch '^[0-9A-F]{64}$') { throw "Unreadable checksum: $sum" }
$date = ([DateTimeOffset]$release.published_at).ToString('yyyy-MM-dd')

$out = Join-Path $root "artifacts\winget\manifests\a\AbbY2\SvaraSaar\$Version"
New-Item -ItemType Directory -Force $out | Out-Null
foreach ($file in Get-ChildItem (Join-Path $PSScriptRoot 'winget-setup') -Filter '*.yaml') {
    $text = (Get-Content $file.FullName -Raw).Replace('{{VERSION}}', $Version).Replace('{{SHA256}}', $sum).Replace('{{RELEASE_DATE}}', $date)
    [IO.File]::WriteAllText((Join-Path $out $file.Name), $text, [Text.UTF8Encoding]::new($false))
}

Write-Host "winget manifests: $out"
Write-Host "Installer SHA256: $sum (from the release's .sha256)"
if (Get-Command winget -ErrorAction SilentlyContinue) { winget validate --manifest $out }
