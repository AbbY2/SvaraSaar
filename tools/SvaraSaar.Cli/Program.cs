using System.CommandLine;
using SvaraSaar.Cli;
using SvaraSaar.Pipeline;

SpeechEngines.Log = Console.Error.WriteLine;

var whisper = new Option<string>("--whisper") { Description = "Whisper model: small-q8_0, small, small-q5_1, base, large-v3-turbo-q5_0", DefaultValueFactory = _ => "small-q8_0" };
var language = new Option<string>("--language") { Description = "Whisper language; 'hi' keeps Hindi in Devanagari and English as English", DefaultValueFactory = _ => "hi" };
var vocabulary = new Option<string>("--vocabulary") { Description = "Names and terms to expect, comma separated", DefaultValueFactory = _ => "" };

var devices = new Command("devices", "List microphones, speakers and apps with audio sessions");
devices.SetAction(_ => Commands.Devices());

var download = new Command("download", "Download the speech-detection and Whisper models") { whisper };
download.SetAction((r, ct) => Commands.DownloadModels(r.GetValue(whisper)!, ct));
var models = new Command("models", "Manage models") { download };

var file = new Argument<FileInfo>("file") { Description = "A recording: WAV, MP3, M4A, AAC, WMA or MP4" };
var save = new Option<bool>("--save") { Description = "Also save the lines into the SvaraSaar database" };
var heardAtOption = new Option<DateTimeOffset?>("--heard-at") { Description = "When the recording started, for example 2026-11-08T10:30 (default: it just ended)" };
var transcribe = new Command("transcribe", "Run a recording through speech detection and Whisper, like live audio") { file, whisper, language, vocabulary, save, heardAtOption };
transcribe.SetAction((r, ct) => Commands.Transcribe(r.GetValue(file)!, r.GetValue(whisper)!, r.GetValue(language)!, r.GetValue(vocabulary)!, r.GetValue(save), r.GetValue(heardAtOption), ct));

var app = new Option<string>("--app") { Description = "Call app to capture: auto, a process name (ms-teams, zoom, chrome), a PID, 'speakers' or 'none'", DefaultValueFactory = _ => "auto" };
var noMic = new Option<bool>("--no-mic") { Description = "Do not capture the microphone" };
var minutes = new Option<double>("--minutes") { Description = "Stop after this many minutes (0 = until Ctrl+C)", DefaultValueFactory = _ => 0 };
var auto = new Option<bool>("--auto") { Description = "Meeting-aware: stay closed until a call app uses the mic, then capture the mic and that app" };
var apps = new Option<string>("--apps") { Description = "With --auto or watch: comma-separated process names that count as call apps (default: Teams, Zoom, Webex, Slack, Discord, browsers)" };
var ignoreSchedule = new Option<bool>("--ignore-schedule") { Description = "With --auto: listen outside work hours too (testing)" };
var everyoneKnows = new Option<bool>("--everyone-knows") { Description = "With --auto: you have told everyone in your calls that notes are taken (skips the per-meeting consent prompt; logged)" };
var listen = new Command("listen", "Listen to the microphone and the call app, transcribe and save live") { app, noMic, minutes, whisper, language, vocabulary, auto, apps, ignoreSchedule, everyoneKnows };
listen.SetAction((r, ct) => r.GetValue(auto)
    ? MeetingCommands.ListenAuto(r.GetValue(apps), r.GetValue(noMic), r.GetValue(minutes), r.GetValue(whisper)!, r.GetValue(language)!, r.GetValue(vocabulary)!, r.GetValue(ignoreSchedule), r.GetValue(everyoneKnows), ct)
    : Commands.Listen(r.GetValue(app)!, r.GetValue(noMic), r.GetValue(minutes), r.GetValue(whisper)!, r.GetValue(language)!, r.GetValue(vocabulary)!, ct));

var watch = new Command("watch", "Show which apps use the microphone and when a meeting starts or ends (captures nothing)") { apps, minutes };
watch.SetAction((r, ct) => MeetingCommands.Watch(r.GetValue(apps), r.GetValue(minutes), ct));

var benchFolder = new Argument<DirectoryInfo>("folder") { Description = "Folder with clips.json and <id>.wav files" };
var configs = new Option<string[]>("--config")
{
    Description = "model:language pairs to compare (language hi, en or auto)",
    DefaultValueFactory = _ => ["small-q8_0:hi", "small-q8_0:en", "small-q8_0:auto"],
    AllowMultipleArgumentsPerToken = true,
};
var benchRun = new Command("run", "Score Whisper settings on the clips: WER, key-word recall, wrong script, speed") { benchFolder, configs };
benchRun.SetAction((r, ct) => Bench.Run(r.GetValue(benchFolder)!, r.GetValue(configs)!, ct));
var from = new Option<FileInfo>("--from") { Description = "clips.json with the sentences to read", Required = true };
var benchRecord = new Command("record", "Record real clips from the microphone by reading the bench sentences") { benchFolder, from };
benchRecord.SetAction((r, ct) => Bench.Record(r.GetValue(benchFolder)!, r.GetValue(from)!, ct));
var bench = new Command("bench", "Speech-to-text accuracy bench") { benchRun, benchRecord };

var day = new Option<string>("--day") { Description = "YYYY-MM-DD (default: today, or all days for process)" };
var conversationId = new Option<long?>("--conversation") { Description = "Process only this conversation id" };
var force = new Option<bool>("--force") { Description = "Make notes even for short or non-work talk" };
var notesProcess = new Command("process", "Make notes for finished conversations with the model in settings.json") { day, conversationId, force };
notesProcess.SetAction((r, ct) => NotesCommands.Process(r.GetValue(day), r.GetValue(conversationId), r.GetValue(force), ct));
var notesDay = new Command("day", "Print the day's hand-off page (to-dos, topics, notes)") { day };
notesDay.SetAction(r => NotesCommands.Day(r.GetValue(day)));
var notesCommand = new Command("notes", "Notes, topics and to-dos") { notesProcess, notesDay };

var keyName = new Argument<string>("name") { Description = "Key name, for example openai or groq" };
var keysSet = new Command("set", "Store an API key encrypted for this Windows user (typed by you, hidden)") { keyName };
keysSet.SetAction(r => NotesCommands.SetKey(r.GetValue(keyName)!));
var keys = new Command("keys", "API keys for opt-in cloud engines") { keysSet };

var settingsCommand = new Command("settings", "Show the settings file path and contents");
settingsCommand.SetAction(_ => NotesCommands.ShowSettings());

var peopleList = new Command("list", "Everyone heard, with talk time and recent lines");
peopleList.SetAction(_ => PeopleCommands.List());
var personId = new Argument<long>("id") { Description = "Person id from `people list`" };
var personName = new Argument<string>("name") { Description = "The real name" };
var isMe = new Option<bool>("--me") { Description = "This voice is you" };
var peopleRename = new Command("rename", "Name a voice (a 'Voice N' placeholder is also replaced in notes and to-dos)") { personId, personName, isMe };
peopleRename.SetAction(r => PeopleCommands.Rename(r.GetValue(personId), r.GetValue(personName)!, r.GetValue(isMe)));
var mergeFrom = new Argument<long>("from") { Description = "Voice to merge away" };
var mergeInto = new Argument<long>("into") { Description = "Voice to keep" };
var peopleMerge = new Command("merge", "The same person was heard as two voices") { mergeFrom, mergeInto };
peopleMerge.SetAction(r => PeopleCommands.Merge(r.GetValue(mergeFrom), r.GetValue(mergeInto)));
var forgetId = new Argument<long>("id") { Description = "Person id from `people list`" };
var peopleForget = new Command("forget", "Delete a person's voice fingerprint and name (their lines stay, without a speaker)") { forgetId };
peopleForget.SetAction(r => DataCommands.Forget(r.GetValue(forgetId)));
var people = new Command("people", "Voices heard: list, rename, merge, forget") { peopleList, peopleRename, peopleMerge, peopleForget };

var exportTo = new Option<string>("--to") { Description = "ZIP file to write (default: exports folder)" };
var dataExport = new Command("export", "Export everything: all tables as JSON and one Markdown page per day, in a ZIP") { exportTo };
dataExport.SetAction(r => DataCommands.Export(r.GetValue(exportTo)));
var yes = new Option<bool>("--yes") { Description = "Do not ask for confirmation" };
var dataDelete = new Command("delete-all", "Permanently delete all transcripts, notes, people, settings and keys (models and exports are kept)") { yes };
dataDelete.SetAction(r => DataCommands.DeleteAll(r.GetValue(yes)));
var data = new Command("data", "Your data: export all, delete all") { dataExport, dataDelete };

var root = new RootCommand("SvaraSaar developer command line") { devices, models, transcribe, listen, watch, bench, notesCommand, people, data, keys, settingsCommand };
return await root.Parse(args).InvokeAsync().ConfigureAwait(false);
