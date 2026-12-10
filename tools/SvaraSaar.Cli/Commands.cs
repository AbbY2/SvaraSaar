using System.Diagnostics;
using System.Globalization;
using NAudio.Wave;
using SvaraSaar.Audio;
using SvaraSaar.Core;
using SvaraSaar.Core.Model;
using SvaraSaar.Core.Models;
using SvaraSaar.Core.Ports;
using SvaraSaar.Core.Settings;
using SvaraSaar.Data;
using SvaraSaar.Pipeline;

namespace SvaraSaar.Cli;

internal static class Commands
{
    public static int Devices()
    {
        Console.WriteLine("Microphones:");
        foreach (var d in AudioCatalog.Microphones())
        {
            Console.WriteLine($"  {(d.IsDefault ? "*" : " ")} {d.Name}   [{d.Id}]");
        }

        Console.WriteLine("Speakers:");
        foreach (var d in AudioCatalog.Speakers())
        {
            Console.WriteLine($"  {(d.IsDefault ? "*" : " ")} {d.Name}");
        }

        Console.WriteLine("Apps with audio sessions (use the name or PID with `listen --app`):");
        foreach (var a in AudioCatalog.AppsPlayingAudio().OrderByDescending(a => a.Active))
        {
            var known = AudioCatalog.KnownCallApps.Contains(a.ProcessName.ToLowerInvariant()) ? " (call app)" : "";
            Console.WriteLine($"  {(a.Active ? "playing" : "idle   ")}  {a.ProcessName} pid {a.ProcessId}{known}  on {a.Endpoint}");
        }

        Console.WriteLine($"Windows build {Environment.OSVersion.Version.Build}: per-app capture " +
                          (Environment.OSVersion.Version.Build >= 20348 ? "supported" : "NOT supported (needs 20348+)"));
        return 0;
    }

    public static async Task<int> DownloadModels(string whisperModel, CancellationToken ct)
    {
        var store = Engines.Store(new AppPaths());
        foreach (var m in new[] { ModelCatalog.SileroVad, ModelCatalog.WhisperModel(whisperModel) })
        {
            Console.WriteLine($"{m.Id}: {await Engines.EnsureAsync(store, m, ct).ConfigureAwait(false)}");
        }

        return 0;
    }

    /// <summary>Run a WAV file through the live path: VAD -> clips -> packed Whisper windows.</summary>
    public static async Task<int> Transcribe(FileInfo file, string whisperModel, string language, string vocabulary, bool save, DateTimeOffset? heardAtStart, CancellationToken ct)
    {
        var paths = new AppPaths();
        var speech = new SpeechSettings { Language = language, Vocabulary = vocabulary };
        using var engines = await Engines.LoadAsync(paths, speech, whisperModel, ct).ConfigureAwait(false);

        var audio = ReadAs16kMono(file.FullName);
        var seconds = audio.Length / (double)Segmenter.SampleRate;
        var heardAt = heardAtStart ?? DateTimeOffset.Now - TimeSpan.FromSeconds(seconds);   // an old recording keeps its real time
        using var vad = engines.NewVad();
        var segmenter = new Segmenter(AudioSourceKind.Call, vad, new CaptureSettings());
        var utterances = segmenter.Feed(audio, heardAt + TimeSpan.FromSeconds(seconds)).Concat(segmenter.Flush()).ToList();
        Console.WriteLine($"{file.Name}: {seconds:0.0} s audio, {utterances.Count} speech clips, " +
                          $"{utterances.Sum(u => u.Audio.Length) / (double)Segmenter.SampleRate:0.0} s of speech");

        var temp = Path.Combine(Path.GetTempPath(), "svarasaar-cli-" + Guid.NewGuid().ToString("N"));
        var spool = new ClipSpool(Path.Combine(temp, "queue"));
        foreach (var u in utterances)
        {
            spool.Enqueue(u);
        }

        var db = save
            ? SvaraSaarDatabase.Open(paths.DatabasePath, DatabaseKey.GetOrCreate(paths.DatabaseKeyPath))
            : SvaraSaarDatabase.Open(Path.Combine(temp, "scratch.db"), key: null);
        try
        {
            var store = new ConversationStore(db, new ConversationSettings());
            using var worker = new TranscriptionWorker(spool, engines.Router, store, speakers: engines.Tracking(db, new SpeakerSettings()));
            worker.LineSaved += (_, s) => Console.WriteLine(Line(s, db));
            worker.Failed += (_, f) => Console.Error.WriteLine($"FAILED: {f.Error.Message}");
            var sw = Stopwatch.StartNew();
            while (await worker.ProcessNextGroupAsync(ct).ConfigureAwait(false) is not null)
            {
            }

            Console.WriteLine($"Transcribed in {sw.Elapsed.TotalSeconds:0.0} s with {engines.Whisper.Name} " +
                              $"({seconds / Math.Max(0.01, sw.Elapsed.TotalSeconds):0.0}x real time). Runtime: {WhisperRuntime()}");
            if (save)
            {
                Console.WriteLine($"Saved to {paths.DatabasePath}");
            }
        }
        finally
        {
            db.Dispose();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(temp, recursive: true);
        }

        return 0;
    }

    /// <summary>Listen live to the microphone and the call app; print and save each line.</summary>
    public static async Task<int> Listen(string app, bool noMic, double minutes, string whisperModel, string language, string vocabulary, CancellationToken ct)
    {
        var paths = new AppPaths();
        paths.EnsureCreated();
        var speech = new SpeechSettings { Language = language, Vocabulary = vocabulary };
        using var engines = await Engines.LoadAsync(paths, speech, whisperModel, ct).ConfigureAwait(false);

        var captures = new List<IAudioCapture>();
        if (!noMic)
        {
            captures.Add(new WasapiAudioCapture(AudioSourceKind.Me, CaptureTarget.Microphone()));
        }

        if (!app.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            if (app.Equals("speakers", StringComparison.OrdinalIgnoreCase))
            {
                captures.Add(new WasapiAudioCapture(AudioSourceKind.Call, CaptureTarget.Speakers()));
            }
            else if (AudioCatalog.FindCallApp(app) is { } found)
            {
                captures.Add(new WasapiAudioCapture(AudioSourceKind.Call,
                    CaptureTarget.Process(found.ProcessId, $"{found.ProcessName} (pid {found.ProcessId})")));
            }
            else
            {
                Console.Error.WriteLine($"No app matching '{app}' has an audio session. Run `svarasaar devices`, " +
                                        "or use --app speakers to capture everything the speakers play.");
                return 2;
            }
        }

        using var db = SvaraSaarDatabase.Open(paths.DatabasePath, DatabaseKey.GetOrCreate(paths.DatabaseKeyPath));
        var store = new ConversationStore(db, new ConversationSettings());
        var spool = new ClipSpool(paths.QueueDir);
        await using var listener = new Listener(captures, engines.NewVad, new CaptureSettings(), spool);
        using var worker = new TranscriptionWorker(spool, engines.Router, store, speakers: engines.Tracking(db, new SpeakerSettings()));
        listener.ClipQueued += (_, _) => worker.Wake();
        worker.LineSaved += (_, s) => Console.WriteLine(Line(s, db));
        worker.Failed += (_, f) => Console.Error.WriteLine($"FAILED: {f.Error.Message}");

        using var watcher = new AudioDeviceWatcher();
        watcher.DefaultDeviceChanged += (_, _) =>
        {
            foreach (var c in captures.OfType<WasapiAudioCapture>().Where(c => c.Target.FollowsDefault))
            {
                _ = c.ReopenAsync();
            }
        };

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (minutes > 0)
        {
            stop.CancelAfter(TimeSpan.FromMinutes(minutes));
        }

        await listener.StartAsync(stop.Token).ConfigureAwait(false);
        foreach (var c in captures.OfType<WasapiAudioCapture>())
        {
            Console.WriteLine($"{Src(c.Source)}: {c.State} {c.DeviceName}{(c.EchoCancellationActive ? " [Windows echo cancellation on]" : "")} {c.Error}");
        }

        Console.WriteLine($"Listening with {engines.Whisper.Name}" + (minutes > 0 ? $" for {minutes} min" : "") + ". Ctrl+C stops.");
        var work = worker.RunAsync(stop.Token);
        try
        {
            await Task.Delay(Timeout.Infinite, stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }

        listener.Flush();
        await work.ConfigureAwait(false);
        while (await worker.ProcessNextGroupAsync(CancellationToken.None).ConfigureAwait(false) is not null)
        {
        }

        Console.WriteLine($"Stopped. {worker.ClipsDone} clips, {worker.AudioSeconds:0} s of speech in {worker.WorkSeconds:0} s. Saved to {paths.DatabasePath}");
        return 0;
    }

    private static float[] ReadAs16kMono(string path) => Audio.AudioFiles.ReadAll16kMono(path);

    private static string Line(Segment s, Microsoft.Data.Sqlite.SqliteConnection db) =>
        string.Create(CultureInfo.InvariantCulture, $"[{s.StartedAt.ToLocalTime():HH:mm:ss} {(s.SpeakerId is { } id ? new SpeakerStore(db).Get(id)?.Name + " " : "")}({Src(s.Source)})] {s.Text}");

    private static string Src(AudioSourceKind s) => s == AudioSourceKind.Me ? "me" : "call";

    private static string WhisperRuntime() =>
        Speech.WhisperNetEngine.RuntimeInfo.Split('\n', 2)[0].Trim();
}
