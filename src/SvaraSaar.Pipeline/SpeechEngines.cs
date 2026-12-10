using Microsoft.Data.Sqlite;
using SvaraSaar.Audio;
using SvaraSaar.Core;
using SvaraSaar.Core.Models;
using SvaraSaar.Core.Settings;
using SvaraSaar.Data;
using SvaraSaar.Speech;

namespace SvaraSaar.Pipeline;

/// <summary>Loads models (downloading when missing) and builds the VAD, speech and voice engines. Shared by the app and the CLI.</summary>
public sealed class SpeechEngines : IDisposable
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(30) };

    /// <summary>Where download messages go (the CLI prints them; the app shows them in its status).</summary>
    public static Action<string>? Log { get; set; }

    private SpeechEngines(string vadPath, WhisperNetEngine whisper, SpeechRouter router, SherpaSpeakerEmbedder? voices)
    {
        VadPath = vadPath;
        Whisper = whisper;
        Router = router;
        Voices = voices;
    }

    public string VadPath { get; }

    public WhisperNetEngine Whisper { get; }

    public SpeechRouter Router { get; }

    /// <summary>Voice fingerprints, or null when speaker ID is off.</summary>
    public SherpaSpeakerEmbedder? Voices { get; }

    public SileroVad NewVad() => new(VadPath);

    /// <summary>Speaker tracking for a transcription worker on this database (null when speaker ID is off).</summary>
    public SpeakerTracking? Tracking(SqliteConnection db, SpeakerSettings settings) =>
        Voices is null ? null : new SpeakerTracking(Voices, new SpeakerStore(db), settings);

    public static ModelStore Store(AppPaths paths) => new(paths.ModelsDir, Http);

    public static async Task<SpeechEngines> LoadAsync(AppPaths paths, SpeechSettings speech, string whisperModel, CancellationToken ct, SpeakerSettings? speakers = null)
    {
        var store = Store(paths);
        var vad = await EnsureAsync(store, ModelCatalog.SileroVad, ct).ConfigureAwait(false);
        var whisperPath = await EnsureAsync(store, ModelCatalog.WhisperModel(whisperModel), ct).ConfigureAwait(false);
        SherpaSpeakerEmbedder? voices = null;
        if ((speakers ?? new SpeakerSettings()).Enabled)
        {
            var voicePath = await EnsureAsync(store, ModelCatalog.SpeakerCamPlus, ct).ConfigureAwait(false);
            voices = new SherpaSpeakerEmbedder(voicePath, (speakers ?? new SpeakerSettings()).MinFingerprintSeconds);
        }

        WhisperRuntime.Configure(speech.Accelerator);
        var whisper = new WhisperNetEngine(whisperPath, whisperModel);
        return new SpeechEngines(vad, whisper, new SpeechRouter(whisper, null, speech), voices);
    }

    /// <summary>Structured download progress (model, bytes, total) for a progress bar.</summary>
    public static Action<ModelInfo, DownloadProgress>? Downloading { get; set; }

    public static async Task<string> EnsureAsync(ModelStore store, ModelInfo model, CancellationToken ct)
    {
        if (store.IsPresent(model))
        {
            return store.PathOf(model);
        }

        Log?.Invoke($"Downloading {model.FileName} ({model.ApproxBytes / 1_000_000} MB, {model.License}) from {model.Url.Host} ...");
        var last = -1;
        var progress = new Progress<DownloadProgress>(p =>
        {
            Downloading?.Invoke(model, p);
            var pct = p.Total is > 0 ? (int)(p.Bytes * 100 / p.Total.Value) : -1;
            if (pct != last && pct % 10 == 0)
            {
                last = pct;
                Log?.Invoke($"  {pct}%  ({p.Bytes / 1_000_000} MB)");
            }
        });
        return await store.EnsureAsync(model, progress, ct).ConfigureAwait(false);
    }

    public void Dispose()
    {
        Whisper.Dispose();
        Voices?.Dispose();
    }
}
