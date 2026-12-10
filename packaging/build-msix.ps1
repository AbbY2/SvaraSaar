<#
.SYNOPSIS
  Builds the SvaraSaar MSIX package (app + svarasaar-mcp), and optionally the .appinstaller (auto-update)
  and winget manifests.

.EXAMPLE
  # Unsigned test build (install needs Developer Mode: Add-AppxPackage -Register is not used; sign it instead)
  .\packaging\build-msix.ps1 -Version 0.1.0

.EXAMPLE
  # Signed sideload build with auto-update from a web folder, plus winget manifests
  .\packaging\build-msix.ps1 -Version 0.2.0 -Publisher "CN=Your Name, O=Your Company, C=IN" `
      -CertificatePath C:\keys\codesign.pfx -UpdateUrl https://downloads.example.com/svarasaar/

.EXAMPLE
  # Store upload (Partner Center signs it and fills Identity)
  .\packaging\build-msix.ps1 -Version 0.2.0 -Store -IdentityName 12345YourCo.SvaraSaar -Publisher "CN=XXXXXXXX-..."

.NOTES
  The certificate password is asked for (never pass it on the command line). Publisher must equal the
  certificate's subject exactly. Output goes to artifacts\msix\.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [ValidatePattern('^\d+\.\d+\.\d+$')] [string] $Version,
    [ValidateSet('x64', 'ARM64')] [string] $Platform = 'x64',
    [string] $Publisher = 'CN=SvaraSaar Dev',
    [string] $IdentityName = 'SvaraSaar.Intelligence',
    [string] $PublisherDisplayName = 'SvaraSaar',
    [string] $CertificatePath,
    [switch] $Store,
    # Web folder the .msix and .appinstaller are uploaded to (ending in /). Turns on auto-update.
    [string] $UpdateUrl
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$app = Join-Path $root 'src\SvaraSaar.App'
$manifest = Join-Path $app 'Package.appxmanifest'
$out = Join-Path $root 'artifacts\msix'
$rid = "win-$($Platform.ToLowerInvariant())"
$mcpOut = Join-Path $root "artifacts\tools-$rid"
$packageVersion = "$Version.0"

if ($Platform -eq 'ARM64') {
    Write-Warning 'The built-in echo canceller (WebRTC) has no ARM64 build; ARM64 PCs use Windows echo cancellation only.'
}

# 1. The MCP server and the CLI, self-contained, share the package's tools\ folder (same .NET runtime and
#    package versions, so the overlapping files are identical).
if (Test-Path $mcpOut) { Remove-Item $mcpOut -Recurse -Force }
foreach ($tool in 'src\SvaraSaar.Mcp\SvaraSaar.Mcp.csproj', 'tools\SvaraSaar.Cli\SvaraSaar.Cli.csproj') {
    Write-Host "Publishing $(Split-Path $tool -Leaf) ($rid)..."
    dotnet publish (Join-Path $root $tool) -c Release -r $rid --self-contained -o $mcpOut -nologo -v q
    if ($LASTEXITCODE) { throw "$tool publish failed" }
}

# 2. Stamp identity and version into the manifest for this build only (restored afterwards).
$original = [IO.File]::ReadAllText($manifest)
try {
    [xml] $xml = $original
    $xml.Package.Identity.Name = $IdentityName
    $xml.Package.Identity.Publisher = $Publisher
    $xml.Package.Identity.Version = $packageVersion
    $xml.Package.Identity.SetAttribute('ProcessorArchitecture', $Platform.ToLowerInvariant())
    $xml.Package.Properties.PublisherDisplayName = $PublisherDisplayName
    $xml.Save($manifest)

    $props = @(
        "-p:Packaged=true", "-p:Platform=$Platform", "-p:RuntimeIdentifier=$rid",
        "-p:McpPublishDir=$mcpOut",
        "-p:Version=$Version", "-p:FileVersion=$packageVersion"
    )
    if ($Store) { $props += '-p:UapAppxPackageBuildMode=StoreUpload' }

    if ($CertificatePath) {
        $secure = Read-Host "Password for $CertificatePath" -AsSecureString
        # MSBuild reads environment variables as properties, so the password never appears in a command line.
        $env:PackageCertificatePassword = [Net.NetworkCredential]::new('', $secure).Password
        $props += "-p:PackageCertificateKeyFile=$((Resolve-Path $CertificatePath).Path)"
    }

    Write-Host "Building the MSIX ($Platform, $packageVersion)..."
    $logFile = Join-Path $root 'artifacts\msix-build.log'
    New-Item -ItemType Directory -Force (Split-Path $logFile) | Out-Null
    dotnet build $app -c Release @props -nologo -v m "-flp:logfile=$logFile;verbosity=minimal" | Out-Null
    if ($LASTEXITCODE) {
        Get-Content $logFile | Select-String 'error' | Select-Object -Unique -First 15 | ForEach-Object { Write-Host $_ -ForegroundColor Red }
        throw "MSIX build failed (full log: $logFile)"
    }
}
finally {
    [IO.File]::WriteAllText($manifest, $original)   # UTF-8 without BOM, exactly as it was
    Remove-Item Env:PackageCertificatePassword -ErrorAction SilentlyContinue
}

$msix = Get-ChildItem $out -Recurse -Filter "*_$($packageVersion)_$($Platform.ToLowerInvariant())*.msix" | Sort-Object LastWriteTime | Select-Object -Last 1
if (-not $msix) { $msix = Get-ChildItem $out -Recurse -Filter '*.msix' | Sort-Object LastWriteTime | Select-Object -Last 1 }
if (-not $msix) { throw "No .msix found under $out" }
$final = Join-Path $out "SvaraSaar_$($Version)_$($Platform.ToLowerInvariant()).msix"
Copy-Item $msix.FullName $final -Force
$sha = (Get-FileHash $final -Algorithm SHA256).Hash
$familyName = & (Join-Path $PSScriptRoot 'package-family-name.ps1') -Name $IdentityName -Publisher $Publisher
Write-Host "Package: $final"
Write-Host "SHA256:  $sha"
Write-Host "Family:  $familyName"
if (-not $CertificatePath -and -not $Store) {
    Write-Warning 'The package is not signed. Windows installs only signed packages: pass -CertificatePath (see packaging\README.md).'
}

# 3. Auto-update: an .appinstaller next to the .msix. Windows checks it on launch and in the background.
if ($UpdateUrl) {
    if (-not $UpdateUrl.EndsWith('/')) { $UpdateUrl += '/' }
    $template = Get-Content (Join-Path $PSScriptRoot 'SvaraSaar.appinstaller.template') -Raw
    $appinstaller = $template.Replace('{{UPDATE_URL}}', $UpdateUrl).Replace('{{VERSION}}', $packageVersion).
        Replace('{{NAME}}', $IdentityName).Replace('{{PUBLISHER}}', [Security.SecurityElement]::Escape($Publisher)).
        Replace('{{ARCH}}', $Platform.ToLowerInvariant()).Replace('{{MSIX}}', (Split-Path $final -Leaf))
    Set-Content (Join-Path $out 'SvaraSaar.appinstaller') $appinstaller -Encoding utf8
    Write-Host "Upload $(Split-Path $final -Leaf) and SvaraSaar.appinstaller to $UpdateUrl; users install from $($UpdateUrl)SvaraSaar.appinstaller"

    # 4. winget manifests pointing at the uploaded .msix.
    $wingetOut = Join-Path $out "winget\$Version"
    New-Item -ItemType Directory -Force $wingetOut | Out-Null
    foreach ($file in Get-ChildItem (Join-Path $PSScriptRoot 'winget') -Filter '*.yaml') {
        $text = (Get-Content $file.FullName -Raw).Replace('{{VERSION}}', $Version).
            Replace('{{INSTALLER_URL}}', "$UpdateUrl$(Split-Path $final -Leaf)").Replace('{{SHA256}}', $sha).
            Replace('{{FAMILY_NAME}}', $familyName).Replace('{{ARCH}}', $Platform.ToLowerInvariant()).
            Replace('{{PUBLISHER_NAME}}', $PublisherDisplayName)
        Set-Content (Join-Path $wingetOut $file.Name) $text -Encoding utf8
    }
    Write-Host "winget manifests: $wingetOut (check with: winget validate `"$wingetOut`")"
}
