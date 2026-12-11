# Packaging SvaraSaar

## GitHub Releases: installer and portable zip

What the Release workflow publishes for every `v*.*.*` tag:

- `build-installer.ps1` → `artifacts\installer\SvaraSaar-<version>-setup-x64.exe` (Inno Setup 6, script in
  `installer\SvaraSaar.iss`). Per-user by default, no admin: installs into `%LOCALAPPDATA%\Programs\SvaraSaar`, Start
  menu shortcut, optional desktop shortcut, uninstaller in Settings › Apps. Uninstalling removes the start-at-sign-in
  entry but keeps the user's data in `%LOCALAPPDATA%\SvaraSaar`. Runs `build-portable.ps1` first when needed.
- `build-portable.ps1` → `artifacts\portable\SvaraSaar-<version>-win-x64.zip`: unzip and run.

Both are self-contained (the .NET and Windows App SDK runtimes are included) and come with a `.sha256` file.

```powershell
winget install JRSoftware.InnoSetup                 # once
.\packaging\build-installer.ps1 -Version 0.3.31
```

The installer also takes `/RELAUNCH=1`: with `/VERYSILENT` it opens SvaraSaar when done. The app's **Update now**
uses it; a normal or scripted silent install never starts the app.

### winget (`winget install AbbY2.SvaraSaar`)

After the Release workflow has published a version, `build-winget.ps1` writes its winget manifests (templates in
`winget-setup\`) with the installer URL, the SHA-256 from the release's `.sha256` and the release date, in the
folder layout of https://github.com/microsoft/winget-pkgs, and runs `winget validate`:

```powershell
.\packaging\build-winget.ps1 -Version 0.3.31     # -> artifacts\winget\manifests\a\AbbY2\SvaraSaar\0.3.31\
```

Submit the folder as a pull request to winget-pkgs (from a fork, or `wingetcreate submit`). Microsoft's checks
run on it and a moderator merges it, usually within a few days. Each later version is a new pull request with the
new folder. (`winget\` holds the older MSIX templates used by `build-msix.ps1`.)

## MSIX

`build-msix.ps1` builds one MSIX holding the app, `svarasaar-mcp` (MCP server) and `svarasaar` (CLI).
Output goes to `artifacts\msix\` (git-ignored).

```powershell
.\packaging\build-msix.ps1 -Version 0.1.0                       # unsigned, for checking only
.\packaging\build-msix.ps1 -Version 0.1.0 -Platform ARM64       # ARM64 (no built-in echo canceller)
```

What the package does:

- **Start at sign-in:** a `StartupTask`. The user turns it on in SvaraSaar (welcome page or Settings) and can
  turn it off in Windows Settings > Apps > Startup. Run unpackaged, the app uses the HKCU Run value instead.
- **Same data as before:** AppData writes are not redirected (`unvirtualizedResources`), so data stays in
  `%LOCALAPPDATA%\SvaraSaar` and the MCP server, started by Claude Code outside the package, opens the same
  encrypted database. Uninstalling the package leaves the data; use "Delete all my data" in Settings first.
- **Commands:** `svarasaar` and `svarasaar-mcp` work from any terminal after install. In Claude Code's MCP
  config the command is just `svarasaar-mcp`.
- **Models are not bundled.** They download on first run (the welcome page shows progress), which keeps the
  package at about 170 MB.

## 1. Signing

Windows installs only signed packages, and the manifest `Publisher` must equal the certificate subject.

**For real users** you need a trusted code-signing certificate: an OV/EV certificate from a CA, or
Azure Trusted Signing. Export it as a `.pfx` and pass it:

```powershell
.\packaging\build-msix.ps1 -Version 0.2.0 -Publisher "CN=Your Name, O=Your Company, L=City, C=IN" -CertificatePath C:\keys\codesign.pfx
```

The script asks for the password; it never goes on the command line. Keep `.pfx` files out of the repo
(`*.pfx` is git-ignored).

**For testing on your own PC only**, a self-signed certificate works. You create it and choose to trust it
(this changes your machine's certificate trust, so do it yourself, as administrator, and remove it after):

```powershell
$cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject "CN=SvaraSaar Dev" -CertStoreLocation Cert:\CurrentUser\My -KeyUsage DigitalSignature -TextExtension @("2.5.29.37={text}1.3.6.1.5.5.7.3.3", "2.5.29.19={text}")
Export-PfxCertificate -Cert $cert -FilePath C:\keys\svarasaar-dev.pfx -Password (Read-Host -AsSecureString "pfx password")
Export-Certificate -Cert $cert -FilePath C:\keys\svarasaar-dev.cer
# As administrator: trust it for app installs
Import-Certificate -FilePath C:\keys\svarasaar-dev.cer -CertStoreLocation Cert:\LocalMachine\TrustedPeople
```

Then build with `-CertificatePath C:\keys\svarasaar-dev.pfx` (Publisher stays `CN=SvaraSaar Dev`) and
install with `Add-AppxPackage .\artifacts\msix\SvaraSaar_0.1.0_x64.msix`.

## 2. Auto-update (website download)

```powershell
.\packaging\build-msix.ps1 -Version 0.2.0 -Publisher "..." -CertificatePath ... -UpdateUrl https://downloads.example.com/svarasaar/
```

Upload `SvaraSaar_0.2.0_x64.msix` and `SvaraSaar.appinstaller` to that folder (served over HTTPS). Users
install from `https://…/SvaraSaar.appinstaller`. Windows checks it every 12 hours and in the background, and
installs newer versions on its own. To ship an update, bump `-Version` and upload both files again.

## 3. winget

`-UpdateUrl` also writes winget manifests to `artifacts\msix\winget\<version>\` with the installer URL,
SHA-256 and package family name filled in. Check them, then submit to
https://github.com/microsoft/winget-pkgs (with `wingetcreate submit`, or a pull request from your fork):

```powershell
winget validate --manifest artifacts\msix\winget\0.2.0
winget install --manifest artifacts\msix\winget\0.2.0     # local test (needs LocalManifestFiles enabled)
```

The package identifier `SvaraSaar.SvaraSaar` is a placeholder: use your publisher name. winget needs the
`.msix` to stay downloadable at that URL, signed with a trusted certificate.

## 4. Microsoft Store

1. Reserve the name in Partner Center and copy the Identity values (Package/Identity/Name and Publisher).
2. Build for upload (the Store signs it):

   ```powershell
   .\packaging\build-msix.ps1 -Version 0.2.0 -Store -IdentityName "12345YourCo.SvaraSaar" -Publisher "CN=XXXXXXXX-XXXX-XXXX-XXXX-XXXXXXXXXXXX" -PublisherDisplayName "Your Co"
   ```

3. Upload the `.msix`. In the submission, explain the restricted capabilities:
   - `runFullTrust`: a desktop app (WinUI 3, Win32 audio capture).
   - `unvirtualizedResources`: the bundled MCP server and CLI run outside the package (started by
     Claude Code or a terminal) and must open the same database in `%LOCALAPPDATA%\SvaraSaar`.
   - Microphone and call audio: recorded only during calls the user has agreed to, processed on the PC.
4. The Store updates the app itself; don't use `-UpdateUrl` for Store builds.

Privacy policy and age rating are needed for the listing. The consent screen and "Delete all my data" cover
the in-app part.
