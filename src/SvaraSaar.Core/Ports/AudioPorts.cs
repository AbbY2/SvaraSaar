using SvaraSaar.Core.Model;

namespace SvaraSaar.Core.Ports;

public enum CaptureState
{
    Stopped,
    Paused,
    Starting,
    Listening,
    Error,
}

/// <summary>Audio converted to 16 kHz mono float. <see cref="EndedAt"/> is when the last sample was heard.</summary>
public sealed record AudioChunk(AudioSourceKind Source, float[] Samples, DateTimeOffset EndedAt);

/// <summary>
/// One capture stream: the microphone, or one call app's audio (per-process loopback). Paused means the
/// device is closed, so the Windows microphone indicator turns off.
/// </summary>
public interface IAudioCapture : IAsyncDisposable
{
    AudioSourceKind Source { get; }

    CaptureState State { get; }

    string? DeviceName { get; }

    /// <summary>Recent loudness 0..1 for the level meter.</summary>
    float Level { get; }

    event EventHandler<AudioChunk>? AudioAvailable;

    Task StartAsync(CancellationToken cancellationToken);

    Task SetPausedAsync(bool paused);
}
