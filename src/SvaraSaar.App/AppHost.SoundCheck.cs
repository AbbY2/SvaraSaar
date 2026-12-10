using SvaraSaar.Audio;
using SvaraSaar.Core;
using SvaraSaar.Pipeline;

namespace SvaraSaar.App;

/// <summary>The sound check in Settings: hear a few seconds from the microphone the way a call would be heard.</summary>
public sealed partial class AppHost
{
    private int _soundChecking;

    /// <summary>The call apps the running session watches (built-in list plus the user's extra ones).</summary>
    private string[] CallApps => [.. AudioCatalog.KnownCallApps, .. Settings.Capture.ExtraCallApps.Select(a => a.ToLowerInvariant())];

    /// <summary>Which apps use the microphone right now and what the session is doing; plus the apps not on the call-app list.</summary>
    public (string Text, IReadOnlyList<string> Others) MicReport()
    {
        var apps = SoundCheck.WhoUsesTheMic(CallApps);
        return (SoundCheck.Describe(apps, Session?.Reason ?? StartError ?? "starting"), apps.Others);
    }

    /// <summary>
    /// Record <paramref name="seconds"/> from the default microphone and write it down with the language and model
    /// SvaraSaar is running with. Nothing is saved. Returns why it could not run as the second value.
    /// </summary>
    public async Task<(SoundCheckResult? Result, string? Problem)> SoundCheckAsync(int seconds, CancellationToken cancellationToken)
    {
        if (PrivateMode)
        {
            return (null, "Private mode is on: nothing is heard.");
        }

        if (_engines is not { } engines)
        {
            return (null, StartError ?? "Speech models are still loading. Try again in a moment.");
        }

        if (Interlocked.Exchange(ref _soundChecking, 1) == 1)
        {
            return (null, "A sound check is already running.");
        }

        try
        {
            await using var recording = new DictationSession(seconds);
            await Task.Run(() => recording.StartAsync(null, cancellationToken), cancellationToken).ConfigureAwait(false);   // MTA, as for calls
            await Task.Delay(TimeSpan.FromSeconds(seconds), cancellationToken).ConfigureAwait(false);
            var audio = await recording.StopAsync().ConfigureAwait(false);
            var result = await Task.Run(async () =>
            {
                using var vad = engines.NewVad();
                return await SoundCheck.RunAsync(audio, vad, engines.Router, Settings.Capture, cancellationToken, engines.Router.Language).ConfigureAwait(false);
            }, cancellationToken).ConfigureAwait(false);
            Events.Log("sound_check", $"{result.Verdict}, {result.SpeechSeconds:0.#} s speech, {result.Engine}");
            return (result, null);
        }
        catch (Exception e) when (e is not OperationCanceledException and not OutOfMemoryException)
        {
            AppLog.Error("sound check failed", e);
            return (null, "Could not use the microphone: " + e.Message);
        }
        finally
        {
            Volatile.Write(ref _soundChecking, 0);
        }
    }

    /// <summary>Add an app (process name) to the call-app list. The running session picks it up at the next start.</summary>
    public void AddCallApp(string processName)
    {
        var name = processName.Trim().ToLowerInvariant();
        if (name.Length == 0 || CallApps.Contains(name))
        {
            return;
        }

        SaveSettings(Settings with { Capture = Settings.Capture with { ExtraCallApps = (string[])[.. Settings.Capture.ExtraCallApps, name] } });
        Events.Log("call_app_added", name);
    }
}
