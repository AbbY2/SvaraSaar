namespace SvaraSaar.Core.Ports;

// Interfaces the pipeline depends on. Implementations live in SvaraSaar.Audio and SvaraSaar.Speech
// (and fakes in the tests), so the pipeline logic is tested with no microphone, model or network.

/// <summary>Speech probability per fixed-size frame of 16 kHz mono audio (Silero VAD in production).</summary>
public interface IVoiceActivityDetector
{
    /// <summary>Samples per frame (Silero: 512 = 32 ms).</summary>
    int FrameSamples { get; }

    float SpeechProbability(ReadOnlySpan<float> frame);

    /// <summary>Forget model state, for example after a pause.</summary>
    void Reset();
}

/// <summary>One recognised piece of text. Times are seconds from the start of the audio passed in.</summary>
public sealed record TranscribedSegment(double Start, double End, string Text, double AvgLogProb, double NoSpeechProb);

public sealed record TranscriptionResult(IReadOnlyList<TranscribedSegment> Segments, string? Language, string Engine);

public sealed record TranscriptionOptions(string? Language, string? Prompt);

public interface ISpeechToTextEngine
{
    /// <summary>Short id shown in status, for example "local:small" or "cloud:whisper-large-v3".</summary>
    string Name { get; }

    /// <summary>True when the engine sends audio off the device.</summary>
    bool IsCloud { get; }

    Task<TranscriptionResult> TranscribeAsync(
        ReadOnlyMemory<float> audio16kMono, TranscriptionOptions options, CancellationToken cancellationToken);
}

/// <summary>A cloud engine hit a usage limit; try again after <see cref="RetryAfter"/>.</summary>
public sealed class RateLimitedException : Exception
{
    public RateLimitedException()
    {
    }

    public RateLimitedException(string message)
        : base(message)
    {
    }

    public RateLimitedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public RateLimitedException(string message, TimeSpan retryAfter)
        : base(message) => RetryAfter = retryAfter;

    public TimeSpan RetryAfter { get; } = TimeSpan.FromMinutes(10);
}

/// <summary>Voice fingerprint (CAM++ via sherpa-onnx in production). Null when the audio is too short.</summary>
public interface ISpeakerEmbedder
{
    float[]? Embed(ReadOnlySpan<float> audio16kMono);
}
