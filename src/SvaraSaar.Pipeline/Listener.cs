using SvaraSaar.Audio;
using SvaraSaar.Core.Model;
using SvaraSaar.Core.Ports;
using SvaraSaar.Core.Settings;

namespace SvaraSaar.Pipeline;

/// <summary>
/// Capture -> speech detection -> clip spool. Each capture gets its own segmenter and VAD instance
/// (the VAD keeps state). Only speech reaches the disk. Pausing closes the devices and flushes any
/// open utterance to the spool.
/// </summary>
public sealed class Listener : IAsyncDisposable
{
    private readonly Func<IVoiceActivityDetector> _vadFactory;
    private readonly CaptureSettings _settings;
    private readonly ClipSpool _spool;
    // Captures can be added while audio flows (the mic joining a call-only listener), so lookups are thread-safe
    // and the list is replaced, never changed in place.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<IAudioCapture, (Segmenter Segmenter, Lock Gate)> _segmenters = [];
    private readonly List<IDisposable> _owned = [];
    private volatile IAudioCapture[] _captures = [];

    public Listener(IReadOnlyList<IAudioCapture> captures, Func<IVoiceActivityDetector> vadFactory, CaptureSettings settings, ClipSpool spool)
    {
        ArgumentNullException.ThrowIfNull(captures);
        _vadFactory = vadFactory ?? throw new ArgumentNullException(nameof(vadFactory));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _spool = spool ?? throw new ArgumentNullException(nameof(spool));
        foreach (var capture in captures)
        {
            Attach(capture);
        }
    }

    private void Attach(IAudioCapture capture)
    {
        var vad = _vadFactory();
        lock (_owned)
        {
            if (vad is IDisposable d)
            {
                _owned.Add(d);
            }

            _segmenters[capture] = (new Segmenter(capture.Source, vad, _settings), new Lock());
            _captures = [.. _captures, capture];
            _echoTried = false;          // a mic joining a call (or the other way round): echo cancellation can start
        }

        capture.AudioAvailable += OnAudio;
    }

    /// <summary>
    /// Add a capture to the running listener and start it: the mic coming back to a call heard without it. The call
    /// capture keeps running, so nothing said at that moment is lost (restarting the listener cut a word or two).
    /// </summary>
    public async Task AddAsync(IAudioCapture capture, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(capture);
        Attach(capture);
        await capture.StartAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Close the captures of one source (the mic, when the call lets go of it) while the others keep running: its open
    /// speech is queued, the device closed. The echo canceller is kept (the call's audio thread may be using it; it is
    /// reused when the mic comes back). Returns how many were closed.
    /// </summary>
    public async Task<int> RemoveAsync(AudioSourceKind source)
    {
        var gone = _captures.Where(c => c.Source == source).ToList();
        foreach (var capture in gone)
        {
            capture.AudioAvailable -= OnAudio;
            await capture.DisposeAsync().ConfigureAwait(false);
            lock (_owned)
            {
                _captures = [.. _captures.Where(c => c != capture)];
            }

            if (_segmenters.TryRemove(capture, out var s))
            {
                IReadOnlyList<Utterance> done;
                lock (s.Gate)
                {
                    done = s.Segmenter.Flush();
                }

                Queue(done);
            }
        }

        return gone.Count;
    }

    /// <summary>A speech clip was written to the spool and is waiting for speech-to-text.</summary>
    public event EventHandler<QueuedClip>? ClipQueued;

    public bool Paused { get; private set; }

    public IReadOnlyList<IAudioCapture> Captures => _captures;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        foreach (var c in _captures)
        {
            await c.StartAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task SetPausedAsync(bool paused)
    {
        Paused = paused;
        foreach (var c in _captures)
        {
            await c.SetPausedAsync(paused).ConfigureAwait(false);
        }

        if (paused)
        {
            Flush();
        }
    }

    /// <summary>End every open utterance now (pause, stop).</summary>
    public void Flush()
    {
        foreach (var (segmenter, gate) in _segmenters.Values)
        {
            IReadOnlyList<Utterance> done;
            lock (gate)
            {
                done = segmenter.Flush();
            }

            Queue(done);
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var c in _captures)
        {
            c.AudioAvailable -= OnAudio;
            await c.DisposeAsync().ConfigureAwait(false);
        }

        Flush();
        foreach (var d in _owned)
        {
            d.Dispose();
        }
    }

    private void OnAudio(object? sender, AudioChunk chunk)
    {
        if (sender is not IAudioCapture capture || !_segmenters.TryGetValue(capture, out var s))
        {
            return;
        }

        var samples = chunk.Samples;
        if (Echo() is { } aec)
        {
            if (capture.Source == AudioSourceKind.Call)
            {
                aec.PushReference(samples);                     // what the speakers play
            }
            else if (capture is not WasapiAudioCapture { EchoCancellationActive: true })
            {
                samples = aec.Process(samples);                 // the mic without the call's voices
            }
        }

        IReadOnlyList<Utterance> done;
        lock (s.Gate)
        {
            done = s.Segmenter.Feed(samples, chunk.EndedAt);
        }

        Queue(done);
    }

    /// <summary>
    /// Built-in echo cancellation (WebRTC AEC3) between the call and the mic. Null = off. Only used when the
    /// listener has both a call and a mic capture.
    /// </summary>
    public Func<EchoCanceller?>? EchoFactory { get; init; }

    private EchoCanceller? _echo;
    private volatile bool _echoTried;

    private EchoCanceller? Echo()
    {
        if (_echoTried)
        {
            return _echo;
        }

        lock (_owned)
        {
            if (!_echoTried && _echo is null)
            {
                var both = _captures.Any(c => c.Source == AudioSourceKind.Call) && _captures.Any(c => c.Source == AudioSourceKind.Me);
                _echo = both ? EchoFactory?.Invoke() : null;
                if (_echo is not null)
                {
                    _owned.Add(_echo);
                }
            }

            _echoTried = true;
        }

        return _echo;
    }

    /// <summary>True when built-in echo cancellation is running.</summary>
    public bool EchoCancelling => _echo is not null;

    private void Queue(IReadOnlyList<Utterance> utterances)
    {
        foreach (var u in utterances)
        {
            ClipQueued?.Invoke(this, _spool.Enqueue(u));
        }
    }

    /// <summary>True when any capture is the given source and currently in speech (for the live indicator).</summary>
    public bool IsHearingSpeech(AudioSourceKind source) =>
        _segmenters.Any(kv => kv.Key.Source == source && kv.Value.Segmenter.InSpeech);
}
