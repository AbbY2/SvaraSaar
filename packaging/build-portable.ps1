<#
.SYNOPSIS
Builds the portable SvaraSaar zip for a GitHub release: SvaraSaar.exe with everything it needs (the .NET and
Windows App SDK runtimes are included), plus the svarasaar CLI and svarasaar-mcp in tools\. Nothing to install:
unzip anywhere and run SvaraSaar.exe. Models are downloaded on first run, as in the MSIX.

.EXAMPLE
.\packaging\build-portable.ps1 -Version 0.3.31
# -> artifacts\portable\SvaraSaar-0.3.31-win-x64.zip (+ .sha256)
#>
param(
    [Parameter(Mandatory)] [ValidatePattern('^\d+\.\d+\.\d+$')] [string] $Version,
    [ValidateSet('x64', 'ARM64')] [string] $Platform = 'x64'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$rid = "win-$($Platform.ToLowerInvariant())"
$out = Join-Path $root 'artifacts\portable'
$name = "SvaraSaar-$Version-$rid"
$folder = Join-Path $out $name
$zip = Join-Path $out "$name.zip"

if (Test-Path $folder) { Remove-Item $folder -Recurse -Force }
if (Test-Path $zip) { Remove-Item $zip -Force }
New-Item -ItemType Directory -Force $folder | Out-Null
$common = @('-c', 'Release', '-r', $rid, '--self-contained', "-p:Version=$Version", "-p:FileVersion=$Version.0", '-nologo', '-v', 'q')

Write-Host "Publishing SvaraSaar ($rid)..."
dotnet publish (Join-Path $root 'src\SvaraSaar.App\SvaraSaar.App.csproj') @common "-p:Platform=$Platform" -o $folder
if ($LASTEXITCODE) { throw 'SvaraSaar publish failed' }

# The CLI and the MCP server share tools\ (same runtime and package versions, so overlapping files are identical).
foreach ($tool in 'src\SvaraSaar.Mcp\SvaraSaar.Mcp.csproj', 'tools\SvaraSaar.Cli\SvaraSaar.Cli.csproj') {
    Write-Host "Publishing $(Split-Path $tool -Leaf) ($rid)..."
    dotnet publish (Join-Path $root $tool) @common -o (Join-Path $folder 'tools')
    if ($LASTEXITCODE) { throw "$tool publish failed" }
}

foreach ($doc in 'LICENSE', 'THIRD-PARTY-NOTICES.md', 'README.md') { Copy-Item (Join-Path $root $doc) $folder }
# Debug symbols are not needed to run it and would double the download.
Get-ChildItem $folder -Recurse -Filter *.pdb | Remove-Item -Force

if (-not (Test-Path (Join-Path $folder 'SvaraSaar.exe'))) { throw 'SvaraSaar.exe is missing from the publish output' }
Write-Host 'Zipping...'
Compress-Archive -Path $folder -DestinationPath $zip -CompressionLevel Optimal
$hash = (Get-FileHash $zip -Algorithm SHA256).Hash
"$hash  $name.zip" | Set-Content "$zip.sha256" -Encoding ascii
Write-Host "Portable: $zip ($([math]::Round((Get-Item $zip).Length / 1MB)) MB)"
Write-Host "SHA256:   $hash"
