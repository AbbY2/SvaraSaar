using NAudio.CoreAudioApi;
using NAudio.Wave;
using SvaraSaar.Core.Model;
using SvaraSaar.Core.Ports;
using CaptureState = SvaraSaar.Core.Ports.CaptureState;

namespace SvaraSaar.Audio;

public enum CaptureTargetKind
{
    /// <summary>A microphone (the Windows default communications mic when no device id is given).</summary>
    Microphone,

    /// <summary>Everything the default speakers play (fallback when no call app is known).</summary>
    SpeakerLoopback,

    /// <summary>Only one process and its children (Windows 10 build 20348+): the call app.</summary>
    ProcessLoopback,
}

public sealed record CaptureTarget(CaptureTargetKind Kind, string? DeviceId = null, uint ProcessId = 0, string? Label = null, bool EchoCancel = false)
{
    /// <summary>
    /// A microphone. <paramref name="echoCancel"/> asks Windows' own acoustic echo cancellation (Windows 11
    /// 22H2+, communications stream) to remove what the speakers play, before speech-to-text.
    /// </summary>
    public static CaptureTarget Microphone(string? deviceId = null, bool echoCancel = true) =>
        new(CaptureTargetKind.Microphone, deviceId, EchoCancel: echoCancel);

    public static CaptureTarget Speakers() => new(CaptureTargetKind.SpeakerLoopback);

    public static CaptureTarget Process(uint processId, string label) =>
        new(CaptureTargetKind.ProcessLoopback, ProcessId: processId, Label: label);

    /// <summary>True when this target follows the Windows default device and must reopen when it changes.</summary>
    public bool FollowsDefault => Kind == CaptureTargetKind.SpeakerLoopback ||
                                  (Kind == CaptureTargetKind.Microphone && DeviceId is null);
}

/// <summary>
/// WASAPI capture through NAudio 3's recorder: microphone, speaker loopback or per-process loopback,
/// converted to 16 kHz mono. Pausing closes the device so the Windows microphone indicator turns off.
/// When the device fails (unplugged, Bluetooth drop) it reopens with backoff.
/// </summary>
public sealed class WasapiAudioCapture : IAudioCapture
{
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(30);

    private readonly CaptureTarget _target;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private WasapiRecorder? _recorder;
    private PcmConverter? _converter;
    private bool _running;
    private bool _paused;
    private TimeSpan _backoff = TimeSpan.FromSeconds(1);

    public WasapiAudioCapture(AudioSourceKind source, CaptureTarget target, TimeProvider? time = null)
    {
        Source = source;
        _target = target ?? throw new ArgumentNullException(nameof(target));
        _time = time ?? TimeProvider.System;
    }

    public event EventHandler<AudioChunk>? AudioAvailable;

    public AudioSourceKind Source { get; }

    public CaptureState State { get; private set; } = CaptureState.Stopped;

    public string? DeviceName { get; private set; }

    public string? Error { get; private set; }

    public float Level { get; private set; }

    public CaptureTarget Target => _target;

    /// <summary>True when Windows echo cancellation is running on this microphone stream.</summary>
    public bool EchoCancellationActive { get; private set; }

    /// <summary>Audio buffers received from Windows since this capture started (for diagnostics).</summary>
    public long BuffersReceived => Interlocked.Read(ref _buffers);

    private long _buffers;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        _running = true;
        await OpenAsync().ConfigureAwait(false);
    }

    public async Task SetPausedAsync(bool paused)
    {
        _paused = paused;
        if (paused)
        {
            await CloseAsync(CaptureState.Paused).ConfigureAwait(false);
        }
        else if (_running)
        {
            await OpenAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Close and open again, for example after the default device changed or the PC resumed.</summary>
    public async Task ReopenAsync()
    {
        if (!_running || _paused)
        {
            return;
        }

        await CloseAsync(CaptureState.Starting).ConfigureAwait(false);
        await OpenAsync().ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        _running = false;
        await CloseAsync(CaptureState.Stopped).ConfigureAwait(false);
        _gate.Dispose();
    }

    private async Task OpenAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_recorder is not null || !_running || _paused)
            {
                return;
            }

            State = CaptureState.Starting;
            WasapiRecorder recorder;
            try
            {
                recorder = await BuildAsync(_target.EchoCancel).ConfigureAwait(false);
            }
            catch (Exception) when (_target.EchoCancel)
            {
                recorder = await BuildAsync(echoCancel: false).ConfigureAwait(false);   // device or Windows without AEC support
            }

            if (_target.EchoCancel && recorder.AcousticEchoCancellationControl is null)
            {
                // The driver offers no controllable echo canceller (seen on Cirrus Logic laptop audio). A
                // communications stream would then only make Windows turn other sounds down, so use a normal one;
                // the transcript-level echo drop still removes call audio the mic picks up.
                await recorder.DisposeAsync().ConfigureAwait(false);
                recorder = await BuildAsync(echoCancel: false).ConfigureAwait(false);
            }

            EchoCancellationActive = recorder.AcousticEchoCancellationControl is not null;
            _converter = new PcmConverter(recorder.WaveFormat);
            recorder.DataAvailable += OnData;
            recorder.RecordingStopped += OnStopped;
            recorder.StartRecording();
            _recorder = recorder;
            DeviceName = _target.Label ?? recorder.DeviceFriendlyName;
            State = CaptureState.Listening;
            Error = null;
            _backoff = TimeSpan.FromSeconds(1);
        }
#pragma warning disable CA1031 // A missing or busy device must never crash capture; it retries.
        catch (Exception e)
#pragma warning restore CA1031
        {
            Fail(e.Message);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<WasapiRecorder> BuildAsync(bool echoCancel)
    {
        var builder = new WasapiRecorderBuilder();
        switch (_target.Kind)
        {
            case CaptureTargetKind.Microphone:
            {
                using var devices = new MMDeviceEnumerator();
                var device = _target.DeviceId is null
                    ? devices.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications)
                    : devices.GetDevice(_target.DeviceId);
                builder.WithDevice(device).WithSharedMode();
                if (echoCancel && devices.TryGetDefaultAudioEndpoint(DataFlow.Render, Role.Communications, out var speakers))
                {
                    // The reference is what the PC plays, so the call's voices are removed from the mic signal.
                    builder.WithCommunicationsMode().WithEchoCancellationReferenceEndpoint(speakers);
                }

                break;
            }

            case CaptureTargetKind.SpeakerLoopback:
            {
                using var devices = new MMDeviceEnumerator();
                builder.WithDevice(devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)).WithLoopbackCapture();
                break;
            }

            case CaptureTargetKind.ProcessLoopback:
                // Process loopback has no device mix format; Microsoft's sample asks for 44.1 kHz 16-bit stereo.
                builder.WithProcessLoopback(_target.ProcessId, ProcessLoopbackMode.IncludeTargetProcessTree)
                       .WithFormat(new WaveFormat(44100, 16, 2));
                break;

            default:
                throw new NotSupportedException(_target.Kind.ToString());
        }

        return await builder.BuildAsync().ConfigureAwait(false);
    }

    private void OnData(ReadOnlySpan<byte> buffer, AudioClientBufferFlags flags, long devicePosition, long qpcPosition)
    {
        Interlocked.Increment(ref _buffers);
        var converter = _converter;
        if (converter is null)
        {
            return;
        }

        var samples = converter.Convert(buffer, flags.HasFlag(AudioClientBufferFlags.Silent));
        if (samples.Length == 0)
        {
            return;
        }

        var sum = 0f;
        foreach (var s in samples)
        {
            sum += s * s;
        }

        Level = Math.Min(1f, MathF.Sqrt(sum / samples.Length) * 8);
        AudioAvailable?.Invoke(this, new AudioChunk(Source, samples, _time.GetUtcNow()));
    }

    private void OnStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception is null || !_running || _paused)
        {
            return;
        }

        Fail(e.Exception.Message);
        _ = Task.Run(async () =>
        {
            await CloseAsync(CaptureState.Error).ConfigureAwait(false);
            await Task.Delay(_backoff).ConfigureAwait(false);
            _backoff = TimeSpan.FromTicks(Math.Min(MaxBackoff.Ticks, _backoff.Ticks * 2));
            await OpenAsync().ConfigureAwait(false);
        });
    }

    private void Fail(string message)
    {
        State = CaptureState.Error;
        Error = message;
        Level = 0;
    }

    private async Task CloseAsync(CaptureState next)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var recorder = _recorder;
            _recorder = null;
            _converter = null;
            if (recorder is not null)
            {
                recorder.DataAvailable -= OnData;
                recorder.RecordingStopped -= OnStopped;
                try
                {
                    recorder.StopRecording();
                }
                catch (InvalidOperationException)
                {
                    // already stopped
                }

                await recorder.DisposeAsync().ConfigureAwait(false);
            }

            Level = 0;
            if (State != CaptureState.Error || next != CaptureState.Starting)
            {
                State = next;
            }
        }
        finally
        {
            _gate.Release();
        }
    }
}
