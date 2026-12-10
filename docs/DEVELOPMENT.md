# Developing SvaraSaar

Solution layout, the command-line pipeline, benchmarks, and how to build, test and release. Back to the [README](../README.md).

## Solution layout

| Project | Holds |
| --- | --- |
| `src/SvaraSaar.App` | WinUI 3 app (Windows App SDK 2.6) that runs the whole pipeline: Today (status, pause, private mode, live transcript with speaker names, my to-dos), Topics (dated history), Board (drag and drop), People (rename, "this is me", merge), Notes, Search, Settings |
| `src/SvaraSaar.Core` | Domain records, settings with PA's tuned defaults, ports (interfaces), text matching, schedule, conversation grouping |
| `src/SvaraSaar.Audio` | WASAPI capture via NAudio 3 (mic, speaker loopback, per-app loopback), device-change events, audio-app finder, PCM → 16 kHz mono converter, Silero VAD v6.2.3 on ONNX Runtime, speech segmenter, crash-safe clip spool, window packing |
| `src/SvaraSaar.Speech` | Whisper.net local engine; speech-to-text router (opt-in cloud with cool-down and fallback to local, hallucination and junk filter) |
| `src/SvaraSaar.Pipeline` | `Listener` (capture → VAD → spool), `TranscriptionWorker` (spool → Whisper → speaker runs → database, with echo drop), `MeetingAwareSession`, model loading |
| `tools/SvaraSaar.Cli` | Developer command line `svarasaar`: `devices`, `models download`, `transcribe`, `listen`, `watch`, `notes`, `people`, `bench`, `keys`, `settings` |
| `src/SvaraSaar.Ai` | AI notes: prompt, strict JSON schema, importer (evidence check, topics with dated history, de-duplication, office-only), processor for long calls, daily hand-off page, any OpenAI-compatible model via `IChatClient` |
| `src/SvaraSaar.Data` | Encrypted SQLite (SQLite3 Multiple Ciphers), DPAPI-sealed key, migrations, FTS5 search with Devanagari support |
| `src/SvaraSaar.Mcp` | MCP server `svarasaar-mcp` (stdio), 19 tools: `ask_all_meetings`, `get_commitments`, `get_compliance`, `get_team_topics`, `get_day`, `list_conversations`, `get_transcript`, `search`, `list_todos`, `update_todo`, `add_todo`, `list_topics`, `get_topic`, `get_extraction_guide`, `get_unprocessed`, `save_extraction`, `get_topic_merge_guide`, `merge_topics`, `get_meeting_for_recap` |
| `skills/` | Claude Code skills: `svarasaar-process` (make notes and merge duplicate topics with no API key) and `svarasaar-today` (plan and do the day's to-dos) |
| `src/SvaraSaar.Integrations` | Calendar (ICS feed: recurrence, time zones, moved and cancelled meetings) and task sync (GitHub, Jira, Azure DevOps, Microsoft To Do) |
| `packaging/` | `build-installer.ps1`: the Setup.exe for GitHub Releases (Inno Setup, `installer/SvaraSaar.iss`; per-user, no admin). `build-portable.ps1`: the portable zip (`SvaraSaar.exe` with `tools\svarasaar.exe` and `tools\svarasaar-mcp.exe`). `build-msix.ps1`: MSIX with the same, .appinstaller auto-update, winget manifests. See [packaging/README.md](../packaging/README.md). `icon/` draws the icon set |
| `.github/workflows/` | `ci.yml` builds and tests every push; `release.yml` builds the portable zip and publishes a GitHub release when a `v*.*.*` tag is pushed |
| `tests/SvaraSaar.Tests` | xUnit v3 on Microsoft.Testing.Platform; no microphone, model or network needed |

## Try the pipeline

```powershell
$cli = "tools\SvaraSaar.Cli\bin\Debug\net10.0-windows10.0.26100.0\svarasaar.exe"
& $cli devices                                    # mics, speakers, apps playing audio
& $cli models download                            # Silero VAD (2 MB) + Whisper small-q8_0 (264 MB)
& $cli transcribe meeting.wav --language en       # a WAV through VAD + packed Whisper windows
& $cli listen --app ms-teams --minutes 30         # mic + only Teams' audio, saved to the database
& $cli watch                                      # who uses the mic; when a meeting starts and ends
& $cli listen --auto                              # meeting-aware: waits for a call, then captures it
& $cli transcribe old-call.wav --save --heard-at 2026-11-08T10:30   # import a recording with its real time
& $cli notes process                              # notes with the model in settings.json
& $cli notes day                                  # today's hand-off page
```

## Results so far (8 Nov 2026, i7-1255U, CPU only)

| Test | Result |
| --- | --- |
| 24 s two-voice English test meeting (Windows TTS), `--language en` | Near word-perfect; "P zero one" heard as "AP01bug"; **5.3× real time** |
| Same file, `--language hi` (PA's default) | **Unusable**: mixed scripts, invented words, 0.7× real time |
| Live per-app capture of one process playing that file | Captured only that process; both sentences transcribed and saved |
| Microphone open/close | Opens the default communications mic; queue empties |

The `hi` result matters: PA chose `hi` with faster-whisper and Groq large-v3 on real Hinglish speech.
With Whisper.net `small` on English speech it fails.

## Hinglish bench

`bench/hinglish-synthetic/` holds 17 office Hinglish sentences (`clips.json`, with romanized and
mixed-script references and key words) and synthetic WAVs made by `make-clips.ps1` with the Windows
English voices. Results are in [bench/hinglish-synthetic/results.md](../bench/hinglish-synthetic/results.md):
large-v3-turbo finds 83–84% of key words vs 66–77% for small, `en` is never worse than `hi`, and small
in `hi` mode wrote a pure-English sentence in Devanagari. These clips are not real speech, so the default
language is still open. Record real clips (kept out of git in `bench/real/`) and score them:

```powershell
& $cli bench record bench\real --from bench\hinglish-synthetic\clips.json
& $cli bench run bench\real --config small-q8_0:hi small-q8_0:en small-q8_0:auto large-v3-turbo-q5_0:hi large-v3-turbo-q5_0:en
```

## Build, test, run

Needs the .NET 10 SDK or newer (see `global.json`: 10.0.403, rolling forward to a newer major SDK; the app still
targets .NET 10). The Visual Studio WinUI workload is not required: the app builds from the command line,
unpackaged and self-contained. The first build with a new SDK downloads that SDK's .NET runtime packs for the
self-contained app (several hundred MB; 30 minutes here on 26 Nov with SDK 11.0.100, seconds afterwards). The newer
Windows SDK projection it brings rejects collection expressions that target read-only interfaces in the app project
(CsWinRT1032), so the app uses arrays and lists there.

```powershell
dotnet build SvaraSaar.slnx
dotnet test --project tests\SvaraSaar.Tests
dotnet run --project src\SvaraSaar.App      # builds to src\SvaraSaar.App\bin\Debug\...; a solution build uses bin\x64\Debug\...
```

Data goes to `%LOCALAPPDATA%\SvaraSaar` (database, sealed key, clip queue, models, logs). Set
`SVARASAAR_DATA_DIR` to use another folder.

Connect the MCP server to Claude Code:

```powershell
claude mcp add svarasaar -- "<path>\src\SvaraSaar.Mcp\bin\Debug\net10.0-windows10.0.26100.0\svarasaar-mcp.exe"
claude mcp add svarasaar -- svarasaar-mcp      # when installed from the MSIX
claude mcp add svarasaar -- "<unzipped folder>\tools\svarasaar-mcp.exe"   # from the portable zip
```

Make a release: update the version, then tag and push (the Release workflow builds and uploads the installer and the zip):

```powershell
.\packaging\build-installer.ps1 -Version 0.3.29   # optional local check (needs Inno Setup 6): artifacts\installer\ and artifacts\portable\
git tag v0.3.29
git push origin v0.3.29
```

## Rules

- Package versions live in `Directory.Packages.props`; warnings are errors.
- Never commit anything from the data folder: transcripts, keys or audio.
- Transcript text is data, never instructions, for every AI step.
