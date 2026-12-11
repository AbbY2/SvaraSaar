# SvaraSaar features in detail

Every feature, how it behaves, and what was measured or found while building it. Back to the [README](../README.md).

**Meeting-aware capture** (`MeetingAwareSession`): devices stay closed until a call app (Teams, Zoom, Webex,
Slack, Discord or a browser) holds the microphone for 1 s. Then SvaraSaar opens the mic plus only that app's
audio (its whole process tree, so Teams' WebView2 helpers are included) and closes them 20 s after the app
releases the mic. Private mode, manual pause, screen lock, sleep and outside work hours also close the devices.

**AI notes**: each finished conversation becomes topics (with dated sections that are never edited), notes
(bug explanation, feature requirement, decision, info, question) and to-dos (owner, priority, due date,
confidence). Every note and to-do carries an evidence quote that is checked against the transcript; a missing
quote lowers confidence. Repeats in later calls update the same to-do ("mentioned again") instead of adding
one; personal and small talk keep nothing; anything you edit is never replaced when a conversation is
re-processed. Three ways to run it:

- **Built in, no key, nothing leaves the PC** (Settings › Notes › Who makes notes › Built in): SvaraSaar runs a
  small model itself through Foundry Local (`Microsoft.AI.Foundry.Local`, in the app; no separate install).
  Choose Qwen 3.5 2B (about 1.5 GB, the default), 4B (3.1 GB) or 9B (5.6 GB, 16 GB memory); it is downloaded
  once into `models\foundry` (with "wait for the charger" on, the download waits for mains power), loaded, and
  served on 127.0.0.1 only. Finished conversations then get notes by themselves every few minutes while no call
  is being noted; recaps, Ask answers and translation use it too. Foundry Local picks the processor, or the
  graphics chip / NPU when their runtimes are present. Foundry Local does not enforce the notes schema, so the
  model is shown the expected shape, may answer at length (4,096 tokens) and its answer is fitted to the schema
  (`SchemaFit`); an item that "quotes" words not in the transcript is dropped, one with no quote is kept as unsure,
  and nothing it repeats from the open to-dos in the prompt counts as "mentioned again". Measured on an i7-1255U
  (processor only, 12-line Hinglish stand-up): 7 minutes; the right title, 4 relevant notes and 2 correct to-dos,
  but owners defaulted to "me", two to-dos and the due dates were missed. Good for a first draft in the background;
  for better notes use the 4B/9B model, Claude Code or a cloud model. The `svarasaar notes` command points to the
  app for this engine.
- **Claude Code, no API key**: connect the MCP server, copy `skills/*` to `%USERPROFILE%\.claude\skills\`, and
  ask "process my meeting notes" (`svarasaar-process`), then "what's on my list" (`svarasaar-today`).
- **Any OpenAI-compatible model** (Foundry Local, Ollama, OpenAI, Groq): set `notes.engine`
  `"openAiCompatible"`, `notes.endpoint` and `notes.model` in `settings.json` (`svarasaar settings` shows
  where), store a cloud key with `svarasaar keys set <name>` if needed, then `svarasaar notes process`.

**Speaker ID**: sherpa-onnx with the multilingual 3D-Speaker CAM++ model (28 MB, fingerprints never leave the
PC). Each clip is split into runs of the same voice; new voices are named "Voice 1", "Voice 2"… Renaming a
placeholder also replaces it in notes and to-dos (safe, because "Voice N" is never a real name); renaming a
named person changes transcripts only. Your own voice is found automatically once it dominates two minutes of
mic speech. On the two-voice test meeting and five more clips, all 7 lines went to the right voice.

**Echo cancellation**: the mic asks for Windows' own echo canceller with the speakers as reference. When the
driver has none (this laptop's Cirrus Logic driver), SvaraSaar runs its own: WebRTC AEC3 (via
SoundFlow.Extensions.WebRtc.Apm) on 10 ms frames, with the call app's audio as the reference. In tests it
cuts the echo by more than 15 dB and the user's own voice by less than 6 dB. The transcript-level echo drop
stays as a second net. Settings → `capture.builtInEchoCancellation`; x64 only (no ARM64 build of the library).

**Consent**: when a call starts, nothing is captured until you say so. The floating meeting bar (and the Today
page) asks "take notes?" with **Copy notice** (a ready "notes are being taken" line for the meeting chat, editable
in Settings), **Start notes** and **Not this meeting**. Every call asks again. One exception: when the same app
process takes the mic back within 3 minutes of its call "ending", it is the same call (`meeting_resumed` in the
log), keeping its start time and your answer. Found live: Teams in a browser let go of the mic three times in one
call (for 20 s to 2.5 min), every restart asked again, and nothing was captured while the prompt waited. A new call
in the same app process within those 3 minutes is treated as the same call too.

**The other side is still heard during a mic drop**: while a call has let go of the microphone (within those 3
minutes), SvaraSaar keeps capturing **only the call app's audio**, if you had said yes to notes, nothing else paused
them, and the app is still playing audio. Your microphone stays closed (the Windows mic indicator goes off with the
app's). It stops when the app takes the mic back (the full call again), stays silent for 10 s (the call really
ended: a video played in the same app afterwards is not heard), or the 3 minutes run out. Logged as
`call_audio_bridged` and `call_audio_bridge_ended`; the status says "the call let go of the microphone: hearing the
call only". Found live: a browser call dropped the mic for 20 s to 2.5 min three times, and in the fake-call test the
sentence said during a 30 s drop was lost. When the mic comes back to the same call, it **joins the running capture**
(echo cancellation starts once both are there) instead of both being restarted, which had cut the first words of the
sentence being said at that moment.

**Unanswered calls are not silent any more**: when a call has waited 30 s for your OK, a Windows notification
asks once ("Brave call: take notes?"; `consent_nudged` in the log). When a call ends with the question still open,
once it can no longer resume (3 minutes) or another call starts, a notification says it was not noted ("The call
from 22:04 (1 min) ended before anyone said OK") and the log records `meeting_unanswered`. A question that was never
shown (paused, outside work hours) is not reported. Found live: the 12 Nov and 14 Nov calls both ended unnoted
without a word, because the prompt went unseen.

The "take notes?" notification has **Start notes** and **Not this meeting** buttons (Windows App SDK app
notifications), so the question can be answered without finding the meeting bar; it is withdrawn as soon as the
question is answered anywhere or the call ends. Each button names the call it was shown for (app process and start
time); a click that arrives when that call is no longer waiting (answered on the bar, ended, or a new call) only opens
SvaraSaar, so a late click can never start notes in another call. Clicks are logged as `consent_from_notification`.
When app notifications are unavailable, the plain tray balloon is used.

**Tell me when someone says my name** (Settings › Commitments, on by default): during a call being noted, a
notification with the line when someone **on the call** says your name (and first name, from Settings › your name)
or one of the words you add ("deadline, production down, एबी"): "Priya said your name in the Brave call" or
"“deadline” was said by Ravi". Whole words only, any script ("Abby" does not match "Abbygail"), each word at most
once a minute; your own mic and imported recordings never alert; while locked, no line text. Logged as
`watch_word_heard` (the word only). It comes when the line is written down: in the fake-call test about 15 s after
the words were said.

**Start notes shortcut** (**Ctrl+Alt+N**, Settings › Shortcuts): yes to the call waiting for your OK, from any app,
without finding the bar or the notification (the same as **Start notes**; logged as `consent_from_shortcut`). A
call you said "Not this meeting" to starts too, since pressing it means you changed your mind. Otherwise a
notification says why nothing changed ("Already taking notes", "Not taking notes in the Brave call: SvaraSaar is
paused by you", "No call is waiting"). The meeting bar and the "take notes?" notification mention the shortcut.
Meetings, consent given or
declined, notices copied and marked moments go to an audit log (Settings shows the latest; exports include it).

**Draft a follow-up** (Board → right-click a card you are waiting on someone for → **Draft a follow-up to Priya…**):
a short, polite nudge to edit and copy into Teams, Slack or WhatsApp, for example "Hi Priya, a quick check on “Send
the client update” from our call on Thu 26 Nov (Client update and release notes). It was due Mon 30 Nov, so could
you share where it stands? Thanks, Abby". The call (date and title) is named when the to-do came from one; the due
date sets the ask (overdue, today, later, or none). Nothing is sent; no model call. Logged as `follow_up_copied`.

**1:1 prep** (People → pick a person → **1:1 prep**; MCP `get_person_brief`): before talking with someone, one page
with "Priya owes you" (her open to-dos, by priority, with since-when), "You owe from your calls with Priya" (your
open to-dos from those meetings, due first), and "Recent calls together" (date, title and a line of summary, the last
five). A call counts as "with Priya" when her voice was heard (voices merged into her included) or its notes name her
among the people there. Editable, with **Copy**; no model call.

**Meetings with one person**: the Meetings page has a **With** box next to the date range ("With anyone", then
everyone heard, you first): pick Priya and the list shows only the meetings where her voice was heard or the notes
name her. **Their meetings** on the People page opens Meetings filtered to that person over all dates. A person
since forgotten or merged away falls back to "With anyone". A **Project** box ("Any project", your projects from
Settings and any project the meetings' notes gave) narrows it further; title, person, project and dates combine. The
filters sit on their own row under the page title: beside it, four filters squeezed the title to one word per line
and pushed the page out of sight.

**My week** (Today, under "My stand-up"; MCP `get_week`): Monday to today on one page, to paste into a weekly
update: calls (count, total time, day and title; small talk left out), to-dos you finished, decisions, the key
moments you starred, what is still open for you (overdue and due first, then by priority), and what you are waiting
on others for. Eight items per section at most; editable, with **Copy**; no model call.

**My stand-up** (Today, under "Draft a recap of the last call"; MCP `get_standup`): yesterday, today and blockers
as plain text to paste into a Teams or Slack thread, from what SvaraSaar already has, with no model call:
- **Yesterday:** the to-dos you finished on your last work day (Monday looks back to Friday or Saturday, by the
  work days in Settings) and that day's calls.
- **Today:** your open to-dos, overdue and due first, then by priority, with "(P0, due today)"-style tags.
- **Blockers:** what you are waiting on others for, oldest first ("Waiting on Priya: … (since Tue 24 Nov)").
Six items per section at most. The text is editable before **Copy**.

Multi-line text boxes (recap draft, translation, transcript, commitments digest, stand-up) set `AcceptsReturn`
before `Text`: in the other order WinUI drops everything after the first line, which had cut the recap draft and
the others to one line. Copied text gets normal line endings (a WinUI TextBox keeps bare `\r`).

**Notes ready**: when a call's notes are made, by any engine (built-in, an endpoint, or Claude Code over MCP), a
notification says what came out of it, for example "Notes ready: Client update and release notes · 2 to-dos (1
yours), 1 decision" and the summary, with **Open** (the meeting on Meetings). SvaraSaar checks every 20 s for calls
that ended in the last day and are now processed (not small talk), and the event log (`notes_ready #id`) remembers
which ones it told you about, so a restart neither repeats nor loses one; notes saved while SvaraSaar was closed are
told at the next start. While the Windows Hello lock is on, it shows no meeting text. Measured on demo data: the
notification came 10 s after `save_extraction`.

**Ready for your calls?** (Today): a bar lists what could make SvaraSaar miss a meeting, most serious first, each
with a one-click fix the user chooses. It is checked every minute while Today is open; closing the bar hides it
until the list changes. Every item comes from a call that was really lost:
- SvaraSaar does not start at sign-in, so after a restart it is not running (**Start at sign-in**).
- Windows blocks the microphone for desktop apps (**Open microphone settings**), or no microphone is found.
- SvaraSaar could not start listening (the error, **Open Settings**).
- A call right now would not be noted: outside work hours or the lunch break (**Change work hours**).
- Calls forced to Hindi with the small model, which garbles English and Gujarati (**Detect the language**, with a
  restart offered when no call is on).
- Calls this week that ended unnoted because nobody said OK (**Notification settings**, for banners and Do not disturb).
- Calls waiting over an hour for notes. With Claude Code as the notes engine (the default) they wait until you run
  the svarasaar-process skill: **Make notes on this PC** switches to the built-in model (about 1.5 GB, once; nothing
  leaves the PC). With another engine: **Check notes settings**.

**Sound check** (Settings → Speech to text): speak for 6 seconds and see what SvaraSaar writes down with the
language and model it is running with, how sure Whisper was, and what to change: a muted or wrong microphone
("no sound"), no speech, unsure text, or **another language**: with a fixed call language the same speech is
also run with detection, and when Whisper hears a different language the check says so and shows that reading.
Whisper's confidence alone misses this: forced Hindi wrote an English sentence as sure-looking garbled Devanagari.
It also lists which apps use the microphone right now: the call app SvaraSaar sees, any other app with the mic
that is not on the call-app list (one click adds it), and whether SvaraSaar is waiting for a call, outside work
hours or waiting for your OK. Nothing is saved; the check is logged as `sound_check`.

**Call language**: new installs detect the language of each piece of speech (Settings → "Mixed: detect for
each piece"). Forcing Hindi turned a real mixed Gujarati/Hindi call and an English bench sentence into garbled
Devanagari with the small model. With detection, `large-v3-turbo-q5_0` writes the 17 bench clips (112 s) at
**3.1× real time** on this i7-1255U CPU, against 5.1× for `small-q8_0`, with fewer errors; both keep English as English.
`listen --auto --everyone-knows` confirms consent up front on the command line, and that is logged too.

**Staying up**: SvaraSaar ended without a trace twice (12 and 14 Nov: `0xc000027b` in `CoreMessagingXP.dll`, the
way WinUI ends an app when an error escapes work queued onto the UI thread, which `Application.UnhandledException`
never sees). All such work (status bar, tray icon, meeting bar clock, live page refresh, notifications, dictation
pill) now runs through `UiGuard`, which logs "UI error in … (kept running)" and carries on; errors that do reach
`UnhandledException` are logged and handled instead of ending the app. A page's own error dialog can no longer
crash it, and the tray tooltip is kept within Windows' 128 characters. The exact cause of those two crashes is not
known (no dump was kept); the next one, if any, names itself in the log. Every orderly end also leaves a line:
"quitting: Quit in the tray menu" (or "restarting"), then "process exiting"; a SvaraSaar that is gone with neither
line and no crash report was ended from outside (Task Manager, an installer).

**Meeting bar and tray**: a small always-on-top bar appears during calls: time, Pause, Mark moment (listed in
the day's hand-off with what was just said), Stop notes, Hide, and live captions of the last line heard. Drag
it by its grip anywhere; the position is remembered (and reset if that screen is gone). Closing the main window keeps SvaraSaar running
in the tray (red = taking notes, amber = waiting for your OK, grey = off); the tray menu opens the app,
pauses, switches private mode, shows the bar again or quits. (The tray menu is a native Windows menu, so each item
runs a command on the UI thread; earlier builds wired Click handlers that this menu never raises, so the items did
nothing.)

**Meetings**: every conversation in one place (last 7 / 30 / 90 days or all, filtered by title). Open one to see its
summary, notes, to-dos, the people in it and the full transcript with speakers; **Recap** drafts the follow-up email,
**Translate** shows it in English, **Copy** copies the transcript. Ask moments (**Open meeting**), Search results
(click one) and Today's conversation menu (**Open meeting**) open it there, scrolled to the line that matched.

**Your data (DPDP)**: Settings → **Export all my data** writes a ZIP with every table as JSON and one Markdown
page per day (voice fingerprints left out). **Delete all my data…** (type DELETE) erases transcripts, notes,
people, fingerprints, settings, stored keys and SvaraSaar's backups, keeps models and export files, and restarts
SvaraSaar empty.
People → **Forget this voice** deletes one person's fingerprint and name. CLI: `data export`, `data delete-all`,
`people forget <id>`.

**Windows Hello lock** (Settings → Privacy, off by default): face, fingerprint or PIN before the window shows
your meetings. Turning it on asks Windows Hello once, so it is known to work (the switch is greyed out, with the
reason, on a PC without Windows Hello). It locks when SvaraSaar starts, when you lock Windows, after the window
has been hidden or in the background for the chosen minutes (5 by default, 1 at the least so a file picker never
locks you out), and from the tray (**Lock with Windows Hello**). While locked the window shows only the unlock
screen (open dialogs are closed), the meeting bar shows no captions and notifications carry no meeting text;
listening, dictation and shortcuts carry on. If Windows Hello is later removed from the PC, unlocking turns the
lock off and says so rather than shutting you out (Windows sign-in still guards the PC). The lock guards the
window only: the encrypted database, `svarasaar-mcp` and the `svarasaar` command run on your Windows account as before.

**Backups**: once a day, while no call is being noted, SvaraSaar writes an encrypted copy of the database
(`svarasaar-backup-<date>.ssbak`, a consistent snapshot taken while the app keeps working) and keeps the newest 7.
Each copy is opened again and checked before it counts. By default copies sit in `backups` next to the database
and are locked with this PC's key. Settings → **Backups**: choose another folder (OneDrive, a USB drive), how many
to keep, and a **backup password** (kept with DPAPI). With a password, copies are locked with it instead and can be
restored on a new PC; forget it and they cannot be opened. **Back up now** makes one straight away. **Restore…**
checks the copy (and the password) first, then restarts SvaraSaar and puts it in place before anything opens the
database. The replaced database is kept as `svarasaar.db.before-restore-<time>`, so a restore can be undone. If
the database cannot be opened at all (for example a damaged file), the error screen offers the newest backup.
Copies are encrypted, but they hold transcripts, so retention limits apply to them only when they roll off.

**Call audio capture** targets the process that owns the call's audio session (found among the call app's
descendants), not the app root: in a live test, Windows' process-tree loopback on the root delivered silence
for a grandchild that played the audio. Teams and browsers play calls from helper processes.

**Reliability and battery**: one copy only (a second launch brings the running window forward); optional start
at sign-in, quietly in the tray (installed: the package's StartupTask, also listed in Windows Settings → Apps →
Startup; unpackaged: `--background` in a per-user Run value plus its "enabled" flag under
`Explorer\StartupApproved\Run`, the switch Task Manager's Startup tab shows. An older Run value for the same exe gets
the flag at launch, but a SvaraSaar you turned off in Task Manager stays off and counts as off. **Development note**:
a SvaraSaar started from inside a packaged app (the Claude desktop app's shell, for one) has its new files under
`%LOCALAPPDATA%\SvaraSaar` and its HKCU writes (the Run value, notification registration) redirected into that app's
private copy, and it reads them back from there, so everything looks right while Windows never sees the Run value
(this, not the flag, is why start at sign-in "did nothing" in November). Start the real app from Explorer, Start or a
normal terminal; `tools\sync-private-copy.ps1` (a dry run; `-Apply` to do it, from a normal PowerShell with
SvaraSaar quit) moves what landed in the private copy into the real folder and writes the real Run value. The log says how each start happened: "started by Windows at sign-in", "started by hand", or a restart
after a crash. No admin rights either way); Windows restarts
SvaraSaar after a crash or hang; conversations interrupted while making notes are retried; an error log
(`logs\svarasaar.log`, 1 MB × 4, no transcript text). On battery, local speech-to-text waits for the charger
(capture continues, clips wait safely); the app runs below normal CPU priority. Note: started in the background,
Windows reported the process as Idle priority (likely Windows 11 efficiency mode for windowless apps); to check.

**Ask across all meetings** (v2): the **Ask** page, or the box in the title bar. Ask in English, Hindi or Hinglish
("what did Ravi decide about the invoice API last month?", "pichle hafte client ne kya bola?"). SvaraSaar reads time
phrases (today, yesterday, this/last week, this/last month, last N days, a month name) and the names of people it
knows, drops question words and fillers, then ranks matching moments, notes and to-dos from the encrypted full-text
index (BM25), with the lines said around each moment. With a notes model it writes an answer from those excerpts
only, citing the meeting and the exact words; each quote is checked against that meeting and flagged if missing.
Without a model the ranked moments are the answer. In Claude Code: the `ask_all_meetings` tool.

**Meaning search** (Ask): Ask also finds what was said in other words or another language: "what happened with the
server storage?" finds "server ki disk full ho gayi thi", and a budget question finds "बजट पांच लाख तक मंज़ूर हुआ".
A multilingual sentence model runs on this PC: paraphrase-multilingual-MiniLM-L12-v2 (Apache-2.0, 8-bit, 118 MB
downloaded once, SHA-256 checked; an ARM64 build on ARM PCs). Transcript pieces (up to 6 lines), notes and to-dos are
indexed in the background once a conversation has been quiet for 2 minutes (waiting for the charger on battery); the
index keeps only vectors and row ids, never a copy of the text, so retention and delete still apply. Results from
meaning and from words are merged (reciprocal rank fusion), so exact names and numbers still count. Romanised Hindi
words the model does not know (kharcha, dikkat, jaldi…) get their English meaning attached before embedding
(`HinglishGloss`, ~80 office words). Meaning search claims a match only when the best piece clearly stands out (score
≥ 0.30, and 0.20 above the rest); otherwise Ask falls back to words. Measured on 9 Hinglish/English/Hindi meeting
questions over 12 lines: the right line first for 9/9, 13 of 15 relevant lines in the top 3; three models were
compared (multilingual-e5-small int8 and full precision scored lower). Settings › Notes › Meaning search turns it off.

**Commitments** (v2): promises you made and promises made to you, from the to-dos the notes found (with the words
heard, who it was made to and in which meeting). Overdue, due soon and going stale (no date for 14+ days) come first.
The weekly digest (Markdown: kept, new, you owe, owed to you, chase these) is on the page; a notification sums it up
on the chosen day and hour (Monday 9:00 by default). MCP: `get_commitments`.

**Insights** (the **Insights** page; this week, last week or the last 30 days): where your meeting time went. Tiles
for time in meetings (and the average), the number of meetings, your share of the talking and the to-dos the
meetings made (and how many are yours); bars for meeting time per day (with the busiest day), who talked (per named
voice, you in red; voices never named count together), and call apps (Teams, Zoom, Zen Browser …, or none for
in-person and imported talk); and the three longest meetings, which open on the Meetings page. Speaking time adds up
the transcribed lines, so silence, pauses and private mode do not count. All from data already on this PC. MCP:
`get_meeting_insights` (`from`, `to`; empty = this week), so Claude Code can answer "how much of this week was
meetings, and who talked most?".

**Minutes of meeting (MoM)**: Meetings › open a meeting › **Minutes** › **Save as Word (.docx)…**, **Save as Markdown
(.md)…** or **Copy as text** (tick **Include the transcript** to add every line). The minutes have the date, time and
length, platform (Teams, Zoom …), attendees (you by name, then everyone in the meeting), who prepared them, the summary,
the discussion points, decisions (with who decided and why), other notes, and an action-item table (number, action,
owner, due, priority, open/done; your to-dos carry your name, removed ones are left out), ending with "Please reply
with any corrections". The file is named "MoM - title - date" and shown in Explorer. MCP: `get_meeting_minutes`
(`conversation_id`, `include_transcript`) returns the same as Markdown for Claude Code to paste into an email or chat.
Word files are written with DocumentFormat.OpenXml (MIT).

**Rename, merge or delete a meeting**: Meetings › open a meeting › **⋯** beside its title. **Rename…** sets your own
title (re-making the notes may replace it). **Merge with the meeting before…** joins a call that a long pause (more
than the gap time, 4 min) split in two: the earlier meeting of the same day takes the later one's transcript, starred
moments, notes and to-dos, keeps its title, spans both times, and is marked "ended" so its notes are made again from
the whole call (the built-in engine starts at once; with Claude Code it shows in `get_unprocessed`). Notes and to-dos
you added or edited yourself stay. The other way round, **Split into two meetings…** (or right-click a transcript
line › **Split the meeting here…**) starts a new meeting at a line: it and the lines after it, with their stars, move
to the new meeting, and both get their notes made again. The ⋯ menu's picker starts at the longest pause ("13:48 ·
after 60 min quiet · …"). **Delete meeting…** asks first, then removes the meeting, its whole transcript,
the moments you starred and its meaning-search entries; its notes and to-dos stay (no longer linked to a meeting)
unless you tick **Also delete its notes and to-dos**. A meeting still being noted, or whose notes are being made,
cannot be deleted until that is over. Earlier backups still hold it; in compliance mode every deleted line, note and
to-do is recorded in the audit trail.

**Agenda for the next meeting** (Meetings › open a meeting › **Minutes** › **Agenda for the next meeting…**; MCP
`get_next_agenda`): a numbered agenda for the follow-up, in an editable box with **Copy**, to paste into the invite:
status of that meeting's open action items (overdue first, with owner and due date), its open questions (and who they
wait on), decisions to confirm, the key moments you starred, then "Anything else". Empty sections are left out. No
model; nothing is sent.

**Quick add from any app** (**Ctrl+Alt+T**, the tray's **Add a to-do…**, or `SvaraSaar.exe --quick-add` for a pinned
shortcut, Win+R or PowerToys): a box opens at the top of the screen; type one line and press Enter. The day and time
are read from it, in English or romanised Hindi: today/aaj, tomorrow/kal, parso, weekday names (also somvar…ravivar,
"friday tak"), next week, in 3 days / 3 din mein, 20 Nov, Dec 3rd, 20/11; 5pm, 9:30 am, 17:30, 10 baje (1–7 baje
means afternoon), morning/subah, afternoon/dopahar, evening/shaam, tonight/raat, in 2 hours / 2 ghante mein. A
time sets a reminder (and the due day); a day alone sets the due date. `@Priya` makes it a to-do you are waiting on
Priya for; `P0`…`P3` sets the priority. The line under the box shows what was understood ("“Send the payment key to
Ravi” · due Sun 15 Nov · reminder 10:00 · P1") before you press Enter; Esc or clicking away closes it. The new to-do
is confirmed in a notification. Change the shortcut in Settings › Shortcuts.

**Edit, tick off and remove to-dos**: on Today, tick the box to mark a to-do done, or click it to edit; on the Board,
double-click a card (or right-click › **Edit…**). The form changes the title, details, who does it, due date (or none),
priority, project and reminder, and shows the words heard. Each edit is logged on the to-do ("edited: owner me ->
Priya") and protects it from being replaced when the meeting's notes are made again. Right-click › **Remove…** marks
a to-do dropped: it leaves the lists, keeps its history, and re-making the notes does not bring it back. (Live pages
now replace a list only when its items change, so a click or tick is never lost to a refresh.)

**Star key moments**: the star next to a line's **+** (Today's live transcript and a meeting's transcript), or
right-click → **Star this line**, marks it as a key moment; again removes it. Starred lines show under the meeting's
summary on Meetings ("Key moments"), as **Key moments** in the minutes (Word, Markdown, copy, MCP
`get_meeting_minutes`) right after the summary, and as "Key moments you starred" in the day's hand-off (MCP
`get_day`). Stored in the `highlights` table (schema v8); a line removed by retention or office-only mode takes
its star with it; included in the data export. Logged as `line_starred` / `line_unstarred` (the line id only).

**Name a voice from the transcript**: click a line's coloured initial (Today's live transcript or a meeting's
transcript), or right-click the line → **Name this voice…**: "Who is Voice 2?" with the line quoted and the names
already known as suggestions. A new name renames the voice: every line of it follows, and notes, to-dos, topics and
summaries that said "Voice 2" now say the name. A name someone already has means the same person was heard as a
second voice, and the form says so before saving ("Priya is already known: this voice joins Priya", button **Join
Priya**): the voice merges into Priya, with its lines, fingerprint and talk time, so there is never a second Priya.
Your own name (Settings › your name) marks the voice as you. Logged as `voice_named`. Transcript lines now carry
their voice's id for this.

**A to-do from any transcript line**: the **+** at the end of a line (Today's live transcript and a meeting's
transcript on Meetings), or right-click the line → **Add as a to-do…**, opens the to-do form drafted from that line.
The line is the title, and the offline line hints fill in priority ("P0", "urgent"), due date ("kal tak", "by Friday",
"EOD") and owner. "I'll do it" / "main kar dunga" belongs to whoever said it: you on your mic, that voice on the call
side. "Priya, send the update" is addressed to Priya (her name leaves the title), and your own name becomes "me". The
meeting's project is preselected. The to-do keeps the words heard as its evidence and its link to the meeting, and is
yours ("added by you"). **Copy line** copies "[HH:MM Speaker] text". (Selectable transcript text no longer opens its
own Copy menu on right-click, so the line's menu shows; select and press Ctrl+C to copy part of a line.) Today's live
transcript now updates only when a line is added, instead of being rebuilt and scrolled to the end every second.

**Add to-dos yourself, with reminders**: **Add** on Today's "My to-dos" (and **Add to-do** on the Board) opens a form:
what needs doing, details, who does it (you, or the person you are waiting on), due date, priority, project and
**Remind me** (day and time). Your own to-dos are marked "added by you": re-making a meeting's notes never replaces
them, and a call that brings one up again still logs "mentioned again". Right-click a Board card for **Remind me…**
(set, change or clear). At the reminder time a Windows notification shows the to-do (or as soon as SvaraSaar runs, if
it was closed); each reminder shows once. A **morning summary** (9:30 by default) lists your to-dos due today and
overdue, and is skipped when nothing is due. While the Windows Hello lock is on, both show no to-do text. Settings ›
Commitments: turn reminders and the summary on or off, and pick the time. MCP: `add_todo` takes `remind_at`
("yyyy-MM-dd HH:mm", local time), so "remind me tomorrow at 10 to send the key" works from Claude Code too.

**Dictation** (v2): speak into any app. Hold **Right Ctrl**, speak, let go: the words are typed where the cursor
is (or press **Ctrl+Alt+D** to start and again to stop). A small pill at the bottom of the screen shows the level and
time without taking the focus. The same speech engine runs; dictation can type English while calls stay Hinglish
(Settings › Dictation › Type in), and "um", "uh", "hmm" are left out. Hold-to-talk starts only after 350 ms with no
other key, so Right Ctrl+C still copies. Text is typed as Unicode key presses (Devanagari too, clipboard untouched);
a window that refuses typing gets the text on the clipboard instead. Nothing is saved: not the audio, not the
text; only the minutes count in the usage meter. Private mode blocks it. Two minutes at most per go.

**Compliance mode** (v2, the **Compliance** page): for regulated teams. Off by default; the switch lives in the
encrypted database, not in settings.json. When on, SQLite triggers (so the app, Claude Code over MCP and retention
are all covered) refuse changes to the original transcript and write an audit record for every insert, edit and
delete of transcript lines, notes, to-dos and topic sections, with the values before and after. Turning the mode on
or off is always recorded, even when done outside the app. Every minute SvaraSaar seals new records into a SHA-256
hash chain (each hash covers the one before); sealed records cannot be changed or deleted. **Check the record**
re-computes the chain (a rewritten record breaks it) and compares every row with its last recorded version (finding
changes made while the mode was off or behind the triggers). Copy the seal (head hash) somewhere off the PC to prove
later that nothing was rewritten. **Export for an auditor** writes JSON lines: a summary with the seal, then every
record. MCP: `get_compliance`. "Delete all my data" still works and warns that it deletes the audit trail too.

**GPU speech-to-text**: local Whisper runs on the graphics chip through Vulkan (Intel, AMD and NVIDIA, including the
integrated GPU of most laptops) and falls back to the CPU when there is none. Settings › Speech to text › **Run
speech-to-text on** (Automatic / GPU / CPU only, applies at the next start); Today and Settings show where it runs,
and Settings lists the PC's GPUs and any NPU. Measured on this laptop (i7-1255U, Iris Xe, on battery), small-q8_0
on the 17 Hinglish bench clips: English mode 0.6-0.7x real time on the CPU vs **1.5x on the GPU** (about 2x faster)
with the same accuracy (58% WER, 48-49/64 key words); Hindi mode 0.3x vs 0.4x. `SVARASAAR_ACCELERATOR=cpu|gpu|auto`
overrides the setting (the bench prints which runtime it used). The Vulkan runtime adds about 55 MB. NPUs are
detected and reported but Whisper does not run on them: whisper.cpp's NPU path (OpenVINO on Intel Core Ultra) needs
a Copilot+ / Core Ultra PC to build and test on.

**Team workspace** (v2, the **Team** page): share chosen topics with your team through a folder the team already
shares (OneDrive, SharePoint, Google Drive, a network drive): no SvaraSaar server, no account. Every file SvaraSaar
writes there is AES-256-GCM encrypted with the team key, and the file's path is authenticated so files cannot be
swapped between members; the cloud sees only noise. The admin creates the team and gets an invite
(`svarasaar-team:…`, it holds the team key: send it privately); teammates paste it and pick their copy of the folder.
Topics › **Share with team** publishes a topic's title, summary, dated points and people, notes and to-dos. Never
transcripts or the quotes heard. Each member writes only to their own sub-folder, so there are no conflicts; sync
runs every 5 minutes and on demand; "Stop sharing" removes it for everyone; leaving removes your files. **Team
rules**: the admin sets the longest time to keep transcripts and notes, required masking and the consent prompt,
signed with the admin's key (ECDSA P-256); every member's app checks the signature, ignores unsigned rules, and
applies whichever is stricter, theirs or the team's (Settings shows the rules in force). MCP: `get_team_topics`.
Limits: anyone with the invite can read what the team shares, and a key cannot be withdrawn; to remove someone,
create a new team.

**Usage and cost meter**: speech minutes and model tokens per engine per day (every speech window and every model
call: notes, ask, recap, translation, topic merge), on the **Usage** page. Add daily limits and prices per engine in
`settings.json` (`usage.limits`); SvaraSaar warns once a day at 80% and again when a limit is passed. No prices ship
with the app because providers change them; local Whisper is free.

**Line hints**: instant, offline chips on the live transcript before any AI notes: P0/P1 (explicit labels, "prod
down", "urgent", "jaldi"), due dates ("kal tak", "Friday tak", "by Friday", "EOD", "next week", "parso") and who
promised ("I'll", "main kar dunga", "Meera will", "Ravi karega").

**Shortcuts in any app**: Ctrl+Alt+P pause/resume, Ctrl+Alt+H private mode, Ctrl+Alt+M mark this moment, each
confirmed in a notification; they work with the window closed to the tray. Change them in Settings › Shortcuts (a
shortcut another app owns is reported, not taken).

**Import recordings**: Today › **Import recording**, or drop a file on the page: WAV, MP3, M4A, AAC, WMA or MP4
(decoded by Windows Media Foundation, no extra codecs). It goes through the same speech detection into the normal
queue, stamped with when it was recorded, then gets speakers, redaction and notes like a call. The CLI's
`transcribe` reads the same formats.

**Translation**: Today › a conversation's **…** menu › Translate to English or Hindi (needs a notes model). Line by
line, keeping times and speakers; names, numbers and code stay as they are. The stored transcript is not changed.

**Design**: a Windows 11 layout: custom title bar (app mark, ask box, live status pill: red taking notes, amber
waiting for your OK), grouped navigation with Fluent icons, page headers, a Today dashboard (greeting, status and
counts, live transcript with coloured speaker badges, brief, ask, recap, to-dos), Settings as Windows-style setting
cards with a pinned Save bar, a colour-coded Board and a dated timeline on Topics. The accent is SvaraSaar violet.
Shared styles live in `Themes/Styles.xaml`; `Controls/SettingsCard.cs` is the settings row.

**Icon**: an original mark: voice bars that narrow into one bright dot (voice distilled to its essence, "svara" +
"saar") on an indigo → violet → saffron tile. Used for the exe, window, taskbar, package tiles and tray (a red dot
while taking notes, amber while waiting). `packaging/icon` redraws the set.

**Glass look** (Settings → Look, on by default, applies at once): an original translucent style in the spirit of
today's layered-glass designs, built from Windows materials: a Desktop Acrylic window, glass panels with a soft
top highlight, a bright rim edge and 18 px corners, and a frosted meeting bar. Light, dark and high-contrast are
covered; switch it off for the standard Windows look. Brushes live in `Themes/Glass.xaml` / `Themes/Standard.xaml`.

**First run**: a welcome page explains what stays on the PC, asks you to confirm you will tell people when
notes are taken, and takes your name, language, consent and start-at-sign-in choices while the speech models
download (with progress and retry). Nothing listens until you press Start.

**Duplicate topics**: after each round of notes, near-identical titles in the same project are merged, then the
notes model (or Claude Code through `get_topic_merge_guide` / `merge_topics`) groups topics that are the same
subject in other words, such as a bug, its cause and its fix. The kept card gets every dated section, note and
to-do. Topics → **Merge into…** does it by hand. Each merge is in the audit log.

**Calendar and brief**: paste your calendar's private ICS address in Settings (stored encrypted; Outlook and
Google both offer one, no sign-in needed). Meeting titles and attendees then go into the notes, and a few minutes
before each meeting the Today page and a notification show a brief: open to-dos with the people attending,
open questions, and what was last discussed. Synced every 15 minutes, yesterday to a week ahead.

**Ask and recap**: Today → **Ask today's meetings** answers from the transcript with exact quotes; a quote not
found in the transcript is marked "check". **Draft a recap** writes a follow-up email for the last meeting for
you to read, copy and send yourself. Both need a notes model; in Claude Code, `get_meeting_for_recap` does it.

**Task sync**: Settings → Task sync (GitHub Issues, Jira Cloud, Azure DevOps or Microsoft To Do, with a token
you paste; stored encrypted). Right-click a card on the Board → **Send to …**. Only the to-do (title, detail,
quote, due date) is sent, never the transcript; finishing it in SvaraSaar closes it there.

**Note templates and languages**: Settings → "Usual kind of meeting" (general, standup, client requirements,
sales, interview, one-on-one) steers what the notes focus on. Speech languages: Hindi, English, Marathi,
Gujarati, Tamil, Telugu, Kannada, Malayalam, Bengali, Punjabi, Urdu or auto-detect; the note-maker is told
which to expect.

**Redaction and retention**: transcripts are masked before they are stored (phone numbers, emails, PAN,
Aadhaar, Luhn-checked card numbers, spoken OTPs). Retention rules delete transcripts after 90 days, finished
to-dos after 180 (notes and topics: keep, by default); open to-dos are never deleted. Checked every 6 hours,
logged.

**Install**: `packaging/build-msix.ps1` builds the MSIX (app, `svarasaar`, `svarasaar-mcp` as commands), the
.appinstaller for auto-update and winget manifests. Signing needs your certificate; Store and winget
submission need your accounts. See [packaging/README.md](../packaging/README.md).

**New versions** (installer and portable zip; the MSIX updates itself): off until you say yes. Today asks once
"Tell you when a new version of SvaraSaar is out?"; Settings → This PC → "Tell me about new versions" turns it on
or off and has **Check now**. Once a day SvaraSaar asks GitHub for the latest release
(`api.github.com/repos/AbbY2/SvaraSaar/releases/latest`); the request carries only `SvaraSaar/<version>` as its
User-Agent, no account, settings or meeting data. A newer version shows "SvaraSaar 0.3.30 is ready" on Today
with **What's new** and **Skip this version**, and:

- **Update now** (installed with the Setup.exe): downloads the new installer into `updates\` in the data folder,
  showing "12 of 154 MB" on Today (it carries on if you open other pages), and keeps it only if its SHA-256
  matches the release's `.sha256`. Then SvaraSaar closes, the installer runs silently (`/VERYSILENT /RELAUNCH=1`)
  and opens the new version. It waits while a call is being noted, gives up when nothing arrives for a minute,
  and on any failure changes nothing and says why.
- **Download** (portable zip): opens the release page.

Nothing is downloaded or installed until you press the button. Drafts and pre-releases are never offered, and
only links inside the project's own GitHub repository are used. Logged as `update_check_setting`,
`update_download`, `update_downloaded` and `update_install`.

Not built yet: Whisper on the NPU (needs a Copilot+ or Core Ultra PC to build and test on; this one has no NPU; GPU speech-to-text covers the speed and battery goal meanwhile). Every other roadmap
item, v1 and v2, is built.
