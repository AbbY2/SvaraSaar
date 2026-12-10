## Download

**SvaraSaar-…-win-x64.zip**: the portable app for Windows 10 (version 2004) or Windows 11, 64-bit.

1. Download the zip and unzip it anywhere (for example `C:\Apps\SvaraSaar`).
2. Run `SvaraSaar.exe`. Nothing else needs installing: the .NET and Windows App SDK runtimes are included.
3. The first run downloads the speech models (a few hundred MB; larger if you pick a bigger model in Settings).

Windows SmartScreen may say "Windows protected your PC" because the exe is not code-signed yet. Choose
**More info → Run anyway** if you trust this download. You can check the file against the `.sha256` file next to it:

```powershell
Get-FileHash .\SvaraSaar-*-win-x64.zip -Algorithm SHA256
```

`tools\svarasaar-mcp.exe` is the MCP server for Claude Code and other MCP clients, and `tools\svarasaar.exe`
is the command-line tool. See the README for both.

Your meetings stay on your PC: transcripts and notes are kept in an encrypted database in
`%LOCALAPPDATA%\SvaraSaar`, and nothing is sent anywhere unless you choose a cloud model in Settings.
