using System.Globalization;
using SvaraSaar.Audio;
using SvaraSaar.Core;
using SvaraSaar.Core.Meetings;
using SvaraSaar.Core.Model;
using SvaraSaar.Core.Ports;
using SvaraSaar.Core.Settings;
using SvaraSaar.Data;
using SvaraSaar.Pipeline;

namespace SvaraSaar.Cli;

internal static class MeetingCommands
{
    /// <summary>Print which apps use the microphone and when a meeting starts or ends. Captures nothing.</summary>
    public static async Task<int> Watch(string? apps, double minutes, CancellationToken ct)
    {
        var probe = new MicUsageProbe(ParseApps(apps));
        var detector = new MeetingDetector();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (minutes > 0)
        {
            stop.CancelAfter(TimeSpan.FromMinutes(minutes));
        }

        Console.WriteLine($"Watching the microphone for: {string.Join(", ", probe.CallApps)}. Ctrl+C stops.");
        var last = "";
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        try
        {
            do
            {
                var users = MicUsageProbe.ActiveMicUsers();
                var text = string.Join(", ", users.Select(u => $"{u.ProcessName} ({u.ProcessId})"));
                if (text != last)
                {
                    Console.WriteLine($"{Now()} mic in use by: {(text.Length == 0 ? "nobody" : text)}");
                    last = text;
                }

                switch (detector.Update(probe.CallAppsUsingMic(), DateTimeOffset.UtcNow))
                {
                    case MeetingStarted s:
                        Console.WriteLine($"{Now()} MEETING STARTED in {s.App.AppName} (pid {s.App.ProcessId})");
                        break;
                    case MeetingEnded e:
                        Console.WriteLine($"{Now()} MEETING ENDED in {e.App.AppName} after {e.Duration:hh\\:mm\\:ss}");
                        break;
                }
            }
            while (await timer.WaitForNextTickAsync(stop.Token).ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
        }

        return 0;
    }

    /// <summary>Meeting-aware listening: devices stay closed until a call app holds the mic.</summary>
    public static async Task<int> ListenAuto(string? apps, bool noMic, double minutes, string whisperModel, string language, string vocabulary, bool ignoreSchedule, bool everyoneKnows, CancellationToken ct)
    {
        var paths = new AppPaths();
        paths.EnsureCreated();
        var settings = new SvaraSaarSettings { Speech = new SpeechSettings { Language = language, Vocabulary = vocabulary } };
        if (everyoneKnows)
        {
            settings = settings with { Consent = settings.Consent with { AskEachMeeting = false } };
        }

        if (ignoreSchedule)
        {
            settings = settings with
            {
                Schedule = settings.Schedule with { WorkHours = settings.Schedule.WorkHours with { Enabled = false } },
            };
        }
        using var engines = await Engines.LoadAsync(paths, settings.Speech, whisperModel, ct, settings.Speakers).ConfigureAwait(false);
        using var db = SvaraSaarDatabase.Open(paths.DatabasePath, DatabaseKey.GetOrCreate(paths.DatabaseKeyPath));
        var store = new ConversationStore(db, settings.Conversations);
        var spool = new ClipSpool(paths.QueueDir);
        using var worker = new TranscriptionWorker(spool, engines.Router, store, speakers: engines.Tracking(db, settings.Speakers));
        worker.LineSaved += (_, s) => Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"[{s.StartedAt.ToLocalTime():HH:mm:ss} {(s.SpeakerId is { } sid ? new SpeakerStore(db).Get(sid)?.Name + " " : "")}({(s.Source == AudioSourceKind.Me ? "me" : "call")})] {s.Text}"));
        worker.Failed += (_, f) => Console.Error.WriteLine($"FAILED: {f.Error.Message}");

        IReadOnlyList<IAudioCapture> Captures(CallAppUse? app)
        {
            var list = new List<IAudioCapture>();
            if (!noMic)
            {
                list.Add(new WasapiAudioCapture(AudioSourceKind.Me, CaptureTarget.Microphone()));
            }

            list.Add(new WasapiAudioCapture(AudioSourceKind.Call, app is null
                ? CaptureTarget.Speakers()
                : CaptureTarget.Process(app.CaptureProcessId, $"{app.AppName} (pid {app.CaptureProcessId})")));
            return list;
        }

        await using var session = new MeetingAwareSession(settings, spool, engines.NewVad, new MicUsageProbe(ParseApps(apps)), Captures);
        var events = new EventLog(db);
        session.Audit = (kind, detail) => events.Log(kind, detail);
        if (everyoneKnows)
        {
            events.Log("consent_given", "--everyone-knows on the command line");
        }

        session.ClipQueued += (_, _) => worker.Wake();
        session.Meeting += (_, e) => Console.WriteLine(e is MeetingStarted
            ? $"{Now()} MEETING STARTED in {e.App.AppName} (pid {e.App.ProcessId})"
            : $"{Now()} MEETING ENDED in {e.App.AppName}");
        session.StatusChanged += (_, s) =>
        {
            Console.WriteLine($"{Now()} {(s.Listening ? "LISTENING" : "off")}: {s.Reason}" + (s.NeedsConsent ? " (confirm in the SvaraSaar app, or run with --everyone-knows)" : ""));
            foreach (var c in session.Captures.OfType<WasapiAudioCapture>())
            {
                Console.WriteLine($"         {(c.Source == AudioSourceKind.Me ? "me  " : "call")} {c.State} {c.DeviceName}{(c.EchoCancellationActive ? " [Windows echo cancellation on]" : "")} {c.Error}");
            }
        };

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (minutes > 0)
        {
            stop.CancelAfter(TimeSpan.FromMinutes(minutes));
        }

        Console.WriteLine($"Meeting-aware mode with {engines.Whisper.Name}. Devices stay closed until a call app uses the mic. Ctrl+C stops.");
        await session.StartAsync(stop.Token).ConfigureAwait(false);
        // The worker has its own stop: stopping it with the listener abandoned the clip being transcribed, and the
        // engine was then disposed while Whisper was still busy ("Cannot dispose while processing"; the clip was lost).
        using var workStop = new CancellationTokenSource();
        var work = worker.RunAsync(workStop.Token);
        try
        {
            await Task.Delay(Timeout.Infinite, stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }

        await session.DisposeAsync().ConfigureAwait(false);       // closes the devices and queues open speech
        for (var waited = 0; spool.Count > 0 && waited < 600; waited++)
        {
            await Task.Delay(500, CancellationToken.None).ConfigureAwait(false);   // the worker writes down what is left
        }

        await workStop.CancelAsync().ConfigureAwait(false);
        await work.ConfigureAwait(false);
        while (await worker.ProcessNextGroupAsync(CancellationToken.None).ConfigureAwait(false) is not null)
        {
        }

        Console.WriteLine($"Stopped. {worker.ClipsDone} clips, {worker.AudioSeconds:0} s of speech. Saved to {paths.DatabasePath}");
        return 0;
    }

    private static string[]? ParseApps(string? apps) =>
        string.IsNullOrWhiteSpace(apps)
            ? null
            : apps.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                  .Select(a => a.ToLowerInvariant()).ToArray();

    private static string Now() => DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
}
