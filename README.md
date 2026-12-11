<div align="center">

<img src="docs/images/icon.png" alt="SvaraSaar icon" width="112" />

# SvaraSaar Intelligence

### स्वर · सार: *the voice, distilled to its essence*

**The essence of every meeting.**

A private meeting assistant for Windows that listens to your calls, writes down who said what in
**Hindi, English and Hinglish**, and turns every conversation into notes, decisions and to-dos, all on your own PC.

[![CI](https://github.com/AbbY2/SvaraSaar/actions/workflows/ci.yml/badge.svg)](https://github.com/AbbY2/SvaraSaar/actions/workflows/ci.yml)
[![Latest release](https://img.shields.io/github/v/release/AbbY2/SvaraSaar?label=download&color=7c3aed)](https://github.com/AbbY2/SvaraSaar/releases/latest)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
![Windows 10 | 11](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4?logo=windows&logoColor=white)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)

[**Download**](https://github.com/AbbY2/SvaraSaar/releases/latest) ·
[About](#-about-svarasaar-intelligence) ·
[Features](#-what-it-does) ·
[Quick start](#-quick-start) ·
[Claude Code & MCP](#-works-with-claude-code-and-other-ai-assistants) ·
[All features in detail](docs/FEATURES.md) ·
[Build from source](docs/DEVELOPMENT.md)

<br />

<img src="docs/images/today.png" alt="The Today page: live transcript with speaker names, your to-dos and quick actions" width="100%" />

</div>

---

## 🪷 About SvaraSaar Intelligence

<table>
  <tr>
    <td width="50%" valign="top">

**स्वर · Svara** is the voice: the sound of speech, a note in music.
**सार · Saar** is the essence: what remains when everything extra is taken away.

**SvaraSaar Intelligence** is software that listens to the voices in your working day and keeps only their
essence: what was decided, who promised what, and what still needs doing. The hour-long call becomes a
page you can read in a minute.

</td>
    <td width="50%" valign="top">

**Our mission**: give every professional a memory for their meetings that is **private**, **honest**
and **made for the way they really speak**.

- **Private**: your conversations stay on your computer.
- **Honest**: every note and to-do carries the exact words it came from, so you can always check it.
- **Made for India**: Hindi, English and Hinglish are first-class, not an afterthought.

</td>
  </tr>
</table>

The icon tells the same story: voice bars narrowing into one bright point, from many words to the one
thing that matters.

> **SvaraSaar** is the app. **SvaraSaar Intelligence** is the project behind it: the app, its command-line
> tools, the MCP server for AI assistants, and the open source code in this repository.

## Why SvaraSaar?

Most meeting tools join your call as a bot, upload the audio to the cloud, and struggle the moment someone
says *"kal tak bhej dena"*. SvaraSaar does it differently:

- 🔒 **Nothing leaves your PC by default.** Speech-to-text runs locally with Whisper; the database is encrypted.
- 🗣️ **Built for how Indian teams really talk.** Hindi, English and the mix of both, plus Marathi, Gujarati,
  Tamil, Telugu, Kannada, Malayalam, Bengali, Punjabi and Urdu.
- 🤖 **No bot in your meeting.** It hears your microphone and the call app's own audio: Teams, Zoom, Webex,
  Slack, Discord or a browser call. No sign-in, no extra participant.
- ✅ **Consent first.** When a call starts it asks *"take notes?"* and records nothing until you say yes.

## ✨ What it does

| | |
| --- | --- |
| 🎙️ **Hears the call, not the whole room** | Starts when a call app picks up the mic, captures only that app's audio and stops when the call ends. Echo cancellation built in. |
| 👥 **Knows who is speaking** | Recognises voices on the PC, so lines say *Priya* and *Ravi* instead of *Speaker 2*. Name a voice once and every past line follows. |
| 📝 **Notes, decisions and to-dos** | Every call becomes topics, bug explanations, feature requirements, decisions and to-dos with an owner, priority and due date, each with the exact words that were said as proof. |
| 📋 **A board for your work** | Drag to-dos between *To do*, *Doing*, *Blocked* and *Done*. See what you promised and what others owe you. Draft a polite follow-up in one click. |
| 🔎 **Ask across all meetings** | *"What did Ravi decide about the invoice API last week?"* or *"pichle hafte client ne kya bola?"*. Answers come with quotes and links to the exact line, and meaning search works across languages. |
| 📄 **Minutes in one click** | Minutes of meeting as Word or Markdown, a recap email draft, your stand-up, your week, and an agenda for the next meeting. |
| ⌨️ **Works from anywhere** | Global shortcuts to start notes, pause, mark a moment or add a to-do (*"send the key to Ravi kal 10 baje"*). Dictate into any app with a key held down. |
| 🛡️ **Private by design** | Encrypted database, phone numbers, emails, PAN, Aadhaar and card numbers masked before saving, retention rules, Windows Hello lock, encrypted backups, export or delete everything (DPDP). |

<table>
  <tr>
    <td width="50%"><img src="docs/images/meetings.png" alt="Meetings: summary, key moments, notes and to-dos of one call" /></td>
    <td width="50%"><img src="docs/images/board.png" alt="Board: to-dos with priority, owner, due date and the words heard" /></td>
  </tr>
  <tr>
    <td align="center"><b>Meetings</b>: summary, key moments, notes and to-dos for every call</td>
    <td align="center"><b>Board</b>: every to-do with its owner, due date and the words heard</td>
  </tr>
  <tr>
    <td width="50%"><img src="docs/images/topics.png" alt="Topics: one subject across many meetings, with a dated history" /></td>
    <td width="50%"><img src="docs/images/insights.png" alt="Insights: meeting time per day, who talked and which call apps" /></td>
  </tr>
  <tr>
    <td align="center"><b>Topics</b>: one subject across many meetings, with a dated history that is never overwritten</td>
    <td align="center"><b>Insights</b>: where your meeting time went, who talked and on which app</td>
  </tr>
</table>

<sub>Screenshots use made-up demo data.</sub>

## 🚀 Quick start

1. **Download** `SvaraSaar-<version>-setup-x64.exe` from the [latest release](https://github.com/AbbY2/SvaraSaar/releases/latest).
2. **Run the installer.** No admin rights needed; it adds SvaraSaar to the Start menu, and you can remove it any
   time from **Settings › Apps**. The app isn't code-signed yet, so Windows SmartScreen may ask first:
   choose **More info → Run anyway**.

   Prefer no installer? Download `SvaraSaar-<version>-win-x64.zip` instead, unzip it anywhere and run `SvaraSaar.exe`.
3. **Follow the welcome screen**: your name, your usual call language, and whether to start at sign-in.
   The speech models download once (a few hundred MB).
4. **Join a call.** SvaraSaar asks *"take notes?"* in a small bar on top. Press **Start notes** (or **Ctrl+Alt+N**).

**Needs** Windows 10 (version 2004 or later) or Windows 11, 64-bit, and about 1.5 GB of free disk space (more for the larger speech or notes models).
Nothing else to install: the .NET runtime and Windows App SDK are included.

You can check the download against the `.sha256` file on the release page:

```powershell
Get-FileHash .\SvaraSaar-0.3.31-setup-x64.exe -Algorithm SHA256
```

## 🧠 Who writes the notes?

Transcription always runs on your PC. For notes you choose one of three options in **Settings › Notes**:

| Option | Key needed | Where the transcript goes |
| --- | --- | --- |
| **Built in** (a small Qwen model run by Foundry Local) | No | Stays on your PC |
| **Claude Code** through the MCP server and the bundled skills | No API key | To Claude, only when you ask it to process notes |
| **Any OpenAI-compatible model** (Ollama, LM Studio, OpenAI, Groq…) | Depends | Wherever you point it (local Ollama keeps it on the PC) |

## 🔌 Works with Claude Code and other AI assistants

SvaraSaar ships an **MCP server** (`tools\svarasaar-mcp.exe`) with tools such as `ask_all_meetings`,
`get_day`, `list_todos`, `add_todo`, `get_commitments`, `get_meeting_minutes` and `get_week`. Your
assistant can then answer *"what's on my plate today?"* or *"draft the minutes of the client call"*
from your own meetings.

```powershell
claude mcp add svarasaar -- "$env:LOCALAPPDATA\Programs\SvaraSaar\tools\svarasaar-mcp.exe"   # installed with the Setup.exe
```

For notes with no API key, copy the folders in [`skills/`](skills) to `%USERPROFILE%\.claude\skills\` and ask
Claude Code to *"process my meeting notes"*, then *"what's on my list?"*.

## 🔐 Privacy and security

- **Local by default**: audio is turned into text on your PC and the clips are deleted once transcribed (unless you choose to keep audio). Cloud
  speech-to-text and cloud notes are opt-in.
- **Encrypted at rest**: SQLite with SQLite3 Multiple Ciphers, with the key sealed to your Windows account (DPAPI).
- **Sensitive data masked** before it is stored: phone numbers, emails, PAN, Aadhaar, card numbers and spoken OTPs.
- **Your rules**: retention periods, office-hours-only capture, private mode, a Windows Hello lock, and a
  tamper-evident audit trail for regulated teams.
- **Yours to take away**: export everything as JSON and Markdown, or delete it all with one button.
- **No surprise network calls**: the new-version check is off until you say yes, and then asks GitHub only for
  the latest version number.

Data lives in `%LOCALAPPDATA%\SvaraSaar`. Please tell the people on your calls when notes are being taken:
SvaraSaar gives you a ready-made line to paste into the meeting chat.

## 🛠️ Built with

C# and .NET 10 · WinUI 3 / Windows App SDK · [Whisper.net](https://github.com/sandrohanea/whisper.net) (whisper.cpp, Vulkan GPU) ·
Silero VAD and sherpa-onnx on ONNX Runtime · NAudio (WASAPI) · WebRTC AEC3 · SQLite3 Multiple Ciphers with FTS5 ·
Microsoft.Extensions.AI · Model Context Protocol C# SDK · Foundry Local

## 📚 Documentation

| | |
| --- | --- |
| [**Features in detail**](docs/FEATURES.md) | Every feature, how it behaves, and what was measured while building it |
| [**Developing SvaraSaar**](docs/DEVELOPMENT.md) | Solution layout, CLI, benchmarks, building, testing and making a release |
| [**Packaging**](packaging/README.md) | Installer, portable zip, MSIX, auto-update and winget |
| [**Third-party notices**](THIRD-PARTY-NOTICES.md) | Licences of every library and model |

## 🧑‍💻 Build from source

```powershell
git clone https://github.com/AbbY2/SvaraSaar.git
cd SvaraSaar
dotnet build SvaraSaar.slnx
dotnet test --project tests\SvaraSaar.Tests
dotnet run --project src\SvaraSaar.App
```

Needs the .NET 10 SDK or newer; Visual Studio isn't required. See [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md) for the full guide.

## 🤝 Contributing

Bug reports, ideas and pull requests are welcome. Please read the [contributing guide](CONTRIBUTING.md) and the
[code of conduct](CODE_OF_CONDUCT.md). Questions and ideas go to
[Discussions](https://github.com/AbbY2/SvaraSaar/discussions); security problems are reported privately as
described in the [security policy](SECURITY.md).

## 📄 License

[MIT](LICENSE) © 2026 Abby. Third-party components and models keep their own licences; see
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
