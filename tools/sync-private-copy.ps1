<#
  Moves what SvaraSaar wrote into the Claude desktop app's private copy of %LOCALAPPDATA% (when it was started from a
  Claude Code session, Windows redirects its new files and HKCU writes there) into the real folder, and writes the
  real "start at sign-in" entry. Run it from a normal PowerShell, not from inside the Claude app.
  Without -Apply it only lists what it would do. Files it replaces are kept as <name>.before-sync.
#>
param([switch]$Apply)
$ErrorActionPreference = 'Stop'
$real = Join-Path $env:LOCALAPPDATA 'SvaraSaar'
$private = Get-ChildItem (Join-Path $env:LOCALAPPDATA 'Packages') -Directory -Filter 'Claude_*' |
    ForEach-Object { Join-Path $_.FullName 'LocalCache\Local\SvaraSaar' } | Where-Object { Test-Path $_ } | Select-Object -First 1
if (Get-Process SvaraSaar -ErrorAction SilentlyContinue) { 'SvaraSaar is running: quit it from the tray first.'; exit 1 }
if (-not $private) { 'No private copy found: nothing to move.' }
else {
    "Private copy: $private"
    foreach ($f in Get-ChildItem $private -Recurse -File) {
        $rel = $f.FullName.Substring($private.Length + 1)
        $target = Join-Path $real $rel
        $old = Get-Item $target -ErrorAction SilentlyContinue
        if ($old -and $old.LastWriteTimeUtc -ge $f.LastWriteTimeUtc -and $old.Length -eq $f.Length) { continue }
        $what = if (-not $old) { 'add' } elseif ($old.LastWriteTimeUtc -lt $f.LastWriteTimeUtc) { 'replace (newer)' } else { 'skip (real one is newer)' }
        "{0,-26} {1}  ({2:N0} bytes, {3:yyyy-MM-dd HH:mm})" -f $what, $rel, $f.Length, $f.LastWriteTime
        if ($Apply -and $what -ne 'skip (real one is newer)') {
            New-Item -ItemType Directory -Force (Split-Path $target) | Out-Null
            if ($old) { Copy-Item $target "$target.before-sync" -Force }
            Copy-Item $f.FullName $target -Force
        }
    }
}

# The Release build of this checkout, wherever it is cloned.
$exe = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\src\SvaraSaar.App\bin\x64\Release\net10.0-windows10.0.26100.0\win-x64\SvaraSaar.exe'))
if (-not (Test-Path $exe)) { "No Release build at $exe (build it first); start at sign-in is left as it is." }
$run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$now = (Get-ItemProperty $run -Name SvaraSaar -ErrorAction SilentlyContinue).SvaraSaar
"Start at sign-in now: $(if ($now) { $now } else { '(not set)' })"
if ($Apply -and -not $now -and (Test-Path $exe)) {
    Set-ItemProperty $run -Name SvaraSaar -Value "`"$exe`" --background"
    'Start at sign-in: set.'
}
if (-not $Apply) { ''; 'Nothing changed. Run again with -Apply to do it.' }
