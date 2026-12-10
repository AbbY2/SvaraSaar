using SvaraSaar.Core.Ports;
using SvaraSaar.Core.Settings;
using SvaraSaar.Core.Text;

namespace SvaraSaar.Speech;

/// <summary>
/// Picks the speech-to-text engine for each window: the opt-in cloud engine when it is allowed and
/// not cooling down, otherwise the local engine. A rate limit pauses the cloud engine until its
/// retry-after time; any other cloud error pauses it for <see cref="SpeechSettings.CloudErrorCooldown"/>.
/// Results are cleaned: likely hallucinations and junk lines are dropped.
/// </summary>
public sealed class SpeechRouter
{
    private readonly ISpeechToTextEngine _local;
    private readonly ISpeechToTextEngine? _cloud;
    private readonly SpeechSettings _settings;
    private readonly TimeProvider _time;
    private DateTimeOffset _cloudPausedUntil = DateTimeOffset.MinValue;

    public SpeechRouter(ISpeechToTextEngine local, ISpeechToTextEngine? cloud, SpeechSettings settings, TimeProvider? time = null)
    {
        _local = local ?? throw new ArgumentNullException(nameof(local));
        _cloud = cloud;
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _time = time ?? TimeProvider.System;
    }

    /// <summary>The call language this router writes in ("" = detected for each piece).</summary>
    public string Language => _settings.Language;

    /// <summary>Why the cloud engine is not being used right now (for the status bar), or null.</summary>
    public string? LastError { get; private set; }

    /// <summary>True when the next window would go to the cloud (no local CPU needed, fine on battery).</summary>
    public bool CloudReady => _cloud is not null && _settings.CloudEnabled && _time.GetUtcNow() >= _cloudPausedUntil;

    public Task<TranscriptionResult> TranscribeAsync(ReadOnlyMemory<float> audio16kMono, CancellationToken cancellationToken) =>
        TranscribeAsync(audio16kMono, null, cancellationToken);

    /// <summary>Transcribe with a one-off language (dictation can type English while meetings stay Hinglish).</summary>
    public async Task<TranscriptionResult> TranscribeAsync(ReadOnlyMemory<float> audio16kMono, string? language, CancellationToken cancellationToken)
    {
        var lang = string.IsNullOrWhiteSpace(language) ? _settings.Language : language;
        var options = new TranscriptionOptions(
            string.IsNullOrWhiteSpace(lang) ? null : lang,
            string.IsNullOrWhiteSpace(_settings.Vocabulary) ? null : _settings.Vocabulary);

        TranscriptionResult? raw = null;
        if (CloudReady)
        {
            try
            {
                raw = await _cloud!.TranscribeAsync(audio16kMono, options, cancellationToken).ConfigureAwait(false);
                LastError = null;
            }
            catch (RateLimitedException e)
            {
                _cloudPausedUntil = _time.GetUtcNow() + e.RetryAfter;
                LastError = $"Cloud limit reached; local model for {Math.Ceiling(e.RetryAfter.TotalMinutes)} min";
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                _cloudPausedUntil = _time.GetUtcNow() + _settings.CloudErrorCooldown;
                LastError = $"Cloud failed ({e.Message}); local model for {_settings.CloudErrorCooldown.TotalMinutes:0} min";
            }
        }

        raw ??= await _local.TranscribeAsync(audio16kMono, options, cancellationToken).ConfigureAwait(false);
        return Clean(raw);
    }

    private TranscriptionResult Clean(TranscriptionResult raw)
    {
        var kept = new List<TranscribedSegment>(raw.Segments.Count);
        foreach (var s in raw.Segments)
        {
            if (s.NoSpeechProb > _settings.HallucinationNoSpeechProb && s.AvgLogProb < _settings.HallucinationMaxLogProb)
            {
                continue;
            }

            var text = TranscriptCleaner.Clean(s.Text);
            if (text.Length > 0)
            {
                kept.Add(s with { Text = text });
            }
        }

        return raw with { Segments = kept };
    }
}
