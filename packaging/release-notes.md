## Download

Two ways to get SvaraSaar for Windows 10 (version 2004) or Windows 11, 64-bit. Both include the .NET and Windows
App SDK runtimes, so nothing else needs installing.

| File | What it is |
| --- | --- |
| **SvaraSaar-…-setup-x64.exe** | **Installer (recommended).** No admin rights needed: installs for you into `%LOCALAPPDATA%\Programs\SvaraSaar`, adds a Start menu shortcut, and can be removed from Settings › Apps. |
| **SvaraSaar-…-win-x64.zip** | Portable app: unzip anywhere (for example `C:\Apps\SvaraSaar`) and run `SvaraSaar.exe`. |

The first run downloads the speech models (a few hundred MB; larger if you pick a bigger model in Settings).
Installing a newer version over an older one keeps your meetings and settings, and so does uninstalling.
SvaraSaar can tell you when a new version is out: Today asks once, and you can change it in
Settings › This PC. It is off until you say yes. If you installed with the Setup.exe, **Update now** then downloads
the new installer, checks it against its `.sha256`, installs it and reopens SvaraSaar.
Windows SmartScreen may say "Windows protected your PC" because the files are not code-signed yet. Choose
**More info → Run anyway** if you trust this download. You can check a file against the `.sha256` file next to it:

```powershell
Get-FileHash .\SvaraSaar-*-setup-x64.exe -Algorithm SHA256
```

`tools\svarasaar-mcp.exe` (in the install or unzipped folder) is the MCP server for Claude Code and other MCP
clients, and `tools\svarasaar.exe` is the command-line tool. See the README for both.

Your meetings stay on your PC: transcripts and notes are kept in an encrypted database in
`%LOCALAPPDATA%\SvaraSaar`, and nothing is sent anywhere unless you choose a cloud model in Settings (or
turn on the new-version check, which asks GitHub only for the latest version number).
