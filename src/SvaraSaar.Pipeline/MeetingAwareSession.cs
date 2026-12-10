using Microsoft.Win32;
using SvaraSaar.Audio;
using SvaraSaar.Core;
using SvaraSaar.Core.Meetings;
using SvaraSaar.Core.Model;
using SvaraSaar.Core.Ports;
using SvaraSaar.Core.Settings;

namespace SvaraSaar.Pipeline;

/// <summary>
/// Whether SvaraSaar is listening, why not, which call it is in and since when, and whether the user's OK
/// is the only thing missing (show the consent prompt).
/// </summary>
public sealed record SessionStatus(bool Listening, string Reason, CallAppUse? Meeting, bool NeedsConsent = false, DateTimeOffset? MeetingSince = null);

public enum SessionNoticeKind
{
    /// <summary>A call has waited <see cref="MeetingAwareSession.NudgeAfter"/> for the user's OK (once per call).</summary>
    ConsentWaiting,

    /// <summary>A call ended (for good) while its consent question was still open: nothing of it was noted.</summary>
    Unanswered,
}

/// <summary>Something the user should hear about now, as a notification.</summary>
public sealed record SessionNotice(SessionNoticeKind Kind, string AppName, DateTimeOffset Since, TimeSpan Length, uint ProcessId = 0)
{
    /// <summary>The notification's title and message; <paramref name="startShortcut"/> (for example Ctrl+Alt+N) is mentioned when set.</summary>
    public (string Title, string Message) Text(TimeZoneInfo zone, string? startShortcut = null)
    {
        ArgumentNullException.ThrowIfNull(zone);
        var app = MeetingInsights.AppName(AppName);
        return Kind switch
        {
            SessionNoticeKind.ConsentWaiting => ($"{app} call: take notes?",
                "SvaraSaar is waiting for your OK and hears nothing until then. Choose Start notes or Not this meeting " +
                "on the meeting bar (or open SvaraSaar)" + (string.IsNullOrWhiteSpace(startShortcut) ? "." : $", or press {startShortcut.Trim()} to start.")),
            _ => ($"{app} call was not noted",
                $"The call from {TimeZoneInfo.ConvertTime(Since, zone).ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture)} " +
                $"({MeetingInsights.Duration(Math.Max(1, Math.Round(Length.TotalMinutes)))}) ended before anyone said OK, so nothing was heard. " +
                "If everyone in your calls already knows, you can turn the question off in Settings."),
        };
    }
}

/// <summary>
/// Decides when to listen and runs the <see cref="Listener"/> only then. In meeting-aware mode (the
/// default) devices stay closed until a call app holds the microphone, then the mic and only that app's
/// audio are captured until the call ends. Listening also stops for private mode, manual pause, screen
/// lock, sleep and outside work hours. Stopping closes the devices, so the Windows mic indicator goes off.
/// </summary>
public sealed class MeetingAwareSession : IAsyncDisposable
{
    // Start-up latency = up to one check + the detector's start delay. Live test: 2 s + 2 s lost the first
    // words of a call, so both are 1 s (one session query per endpoint per second is cheap).
    private static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(1);

    /// <summary>
    /// A call that picks the mic up again this soon after it "ended", in the same app process, is the same
    /// meeting: same start time, and the user's yes or no carries over. Found live (12 Nov, Teams in a
    /// browser): the browser let go of the mic for 20 s to 2.5 min three times in one call, each restart asked
    /// for consent again, and nothing was captured while the prompt waited.
    /// </summary>
    public static readonly TimeSpan ResumeWithin = TimeSpan.FromMinutes(3);

    /// <summary>
    /// How long a call may wait for the user's OK before a notification nudges. Found live twice (12 and 14 Nov): the
    /// question sat unanswered (the bar can be hidden or unnoticed) and whole calls went unnoted without a word.
    /// </summary>
    public static readonly TimeSpan NudgeAfter = TimeSpan.FromSeconds(30);

    // The detector's default end delay: a call "ended" this long after the app let go of the mic.
    private static readonly TimeSpan EndDelay = TimeSpan.FromSeconds(20);

    private readonly SvaraSaarSettings _settings;
    private readonly ClipSpool _spool;
    private readonly Func<IVoiceActivityDetector> _vadFactory;
    private readonly IMicUsageSource _mics;
    private readonly Func<CallAppUse?, IReadOnlyList<IAudioCapture>> _captureFactory;
    private readonly TimeProvider _time;
    private readonly bool _watchSystem;
    private readonly ListeningPolicy _policy = new();
    private readonly MeetingDetector _detector = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private Listener? _listener;
    private CallAppUse? _listenerApp;
    private Task? _loop;
    private SessionStatus _status = new(false, "starting", null);
    private bool _disposed;
    private DateTimeOffset? _meetingSince;
    private EndedMeeting? _lastEnded;
    private bool _asked;      // the consent question was shown in this call (not just pending behind work hours etc.)
    private bool _nudged;     // the "waiting for your OK" notification went out for this call

    /// <summary>The meeting that just ended and what the user had decided in it, for <see cref="ResumeWithin"/>.</summary>
    private sealed record EndedMeeting(uint ProcessId, string AppName, DateTimeOffset At, DateTimeOffset Since, PauseReasons Decision, bool Asked, bool Nudged,
        CallAppUse App, bool WasListening);

    /// <summary>
    /// How long the call app may stay silent before the call-only capture of a mic drop stops (a call keeps its audio
    /// stream open between words; a call that really ended goes quiet).
    /// </summary>
    public static readonly TimeSpan QuietEndsBridge = TimeSpan.FromSeconds(10);

    private CallAppUse? _bridge;             // the call heard without the mic, during a mic drop
    private DateTimeOffset? _bridgeQuietSince;
    private bool _listenerCallOnly;

    /// <summary>Notifications for the user: a call waiting for the OK, and a call that ended unnoted.</summary>
    public event EventHandler<SessionNotice>? Notice;

    /// <summary>Built-in echo cancellation for each listener (null = off).</summary>
    public Func<EchoCanceller?>? EchoFactory { get; set; }

    /// <summary>True when the running listener cancels echo itself.</summary>
    public bool EchoCancelling => _listener?.EchoCancelling == true;

    /// <summary>Where consent decisions are recorded (kind, detail); the app writes them to the events table.</summary>
    public Action<string, string>? Audit { get; set; }

    public MeetingAwareSession(
        SvaraSaarSettings settings,
        ClipSpool spool,
        Func<IVoiceActivityDetector> vadFactory,
        IMicUsageSource mics,
        Func<CallAppUse?, IReadOnlyList<IAudioCapture>> captureFactory,
        TimeProvider? time = null,
        bool watchSystemEvents = true)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _spool = spool ?? throw new ArgumentNullException(nameof(spool));
        _vadFactory = vadFactory ?? throw new ArgumentNullException(nameof(vadFactory));
        _mics = mics ?? throw new ArgumentNullException(nameof(mics));
        _captureFactory = captureFactory ?? throw new ArgumentNullException(nameof(captureFactory));
        _time = time ?? TimeProvider.System;
        _watchSystem = watchSystemEvents;
        if (settings.Capture.MeetingAwareOnly)
        {
            _policy.Set(PauseReasons.NoMeeting, true);
        }
    }

    public event EventHandler<SessionStatus>? StatusChanged;

    public event EventHandler<MeetingEvent>? Meeting;

    public event EventHandler<QueuedClip>? ClipQueued;

    public SessionStatus Status => _status;

    /// <summary>The running listener's captures (empty when not listening), for the status bar.</summary>
    public IReadOnlyList<IAudioCapture> Captures => _listener?.Captures ?? [];

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (_watchSystem)
        {
            SystemEvents.SessionSwitch += OnSessionSwitch;
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
        }

        await TickAsync().ConfigureAwait(false);
        _loop = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(CheckEvery, _time);
            try
            {
                while (await timer.WaitForNextTickAsync(_stop.Token).ConfigureAwait(false))
                {
                    await TickAsync().ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
            }
        }, CancellationToken.None);
    }

    public Task SetManualPauseAsync(bool paused) => SetAsync(PauseReasons.Manual, paused);

    public Task SetPrivateAsync(bool on) => SetAsync(PauseReasons.Private, on);

    /// <summary>The user confirmed that everyone in the meeting knows notes are being taken.</summary>
    public Task ConfirmConsentAsync()
    {
        Audit?.Invoke("consent_given", MeetingText());
        _policy.Set(PauseReasons.MeetingDeclined, false);
        return SetAsync(PauseReasons.AwaitingConsent, false);
    }

    /// <summary>The user chose not to take notes in this meeting (until it ends). Also stops notes mid-meeting.</summary>
    public Task DeclineMeetingAsync()
    {
        Audit?.Invoke("consent_declined", MeetingText());
        _policy.Set(PauseReasons.AwaitingConsent, false);
        return SetAsync(PauseReasons.MeetingDeclined, true);
    }

    /// <summary>One check: schedule, then who uses the mic, then start or stop listening. Public for tests.</summary>
    public async Task TickAsync()
    {
        var now = _time.GetUtcNow();
        _policy.SetSchedule(ListeningSchedule.OffReason(_settings.Schedule, TimeZoneInfo.ConvertTime(now, _time.LocalTimeZone).DateTime));
        if (_settings.Capture.MeetingAwareOnly && _detector.Update(_mics.CallAppsUsingMic(), now) is { } e)
        {
            const PauseReasons decision = PauseReasons.AwaitingConsent | PauseReasons.MeetingDeclined;
            var started = e is MeetingStarted;
            var resumed = false;
            if (!started)
            {
                _lastEnded = _meetingSince is { } since
                    ? new EndedMeeting(e.App.ProcessId, e.App.AppName, e.At, since, _policy.Reasons & decision, _asked, _nudged,
                        _listenerApp ?? e.App, _listener is not null && !_listenerCallOnly)
                    : null;
                _meetingSince = null;
                _policy.Set(decision, false);
            }
            else if (_lastEnded is { } last && last.ProcessId == e.App.ProcessId && e.At - last.At <= ResumeWithin)
            {
                // The same call came back: keep its start time and the user's answer (or the open question).
                resumed = true;
                _meetingSince = last.Since;
                _asked = last.Asked;
                _nudged = last.Nudged;
                _policy.Set(PauseReasons.AwaitingConsent, last.Decision.HasFlag(PauseReasons.AwaitingConsent));
                _policy.Set(PauseReasons.MeetingDeclined, last.Decision.HasFlag(PauseReasons.MeetingDeclined));
            }
            else
            {
                // Each new meeting asks again; a decision never carries over to the next call.
                ReportUnanswered(force: true);
                _meetingSince = e.At;
                _asked = false;
                _nudged = false;
                _policy.Set(PauseReasons.AwaitingConsent, _settings.Consent.AskEachMeeting);
                _policy.Set(PauseReasons.MeetingDeclined, false);
            }

            if (started)
            {
                _lastEnded = null;
            }

            _policy.Set(PauseReasons.NoMeeting, !started);
            Audit?.Invoke(resumed ? "meeting_resumed" : started ? "meeting_started" : "meeting_ended", $"{e.App.AppName} (pid {e.App.ProcessId})");
            Meeting?.Invoke(this, e);
        }

        _bridge = Bridge(now);
        await ApplyAsync().ConfigureAwait(false);
        Nudge(now);
        ReportUnanswered(force: false);
    }

    /// <summary>
    /// The call to keep hearing (call audio only) while it has let go of the microphone: within <see cref="ResumeWithin"/>
    /// of the meeting "ending", only when notes were being taken (the user said yes and nothing else paused them), and
    /// only while the call app still plays audio. Found live (12 Nov, and the fake-call test): a browser let go of the mic
    /// for 20 s to 2.5 min, and everything the other side said meanwhile was lost. The microphone stays closed.
    /// </summary>
    private CallAppUse? Bridge(DateTimeOffset now)
    {
        if (!_settings.Capture.MeetingAwareOnly || _detector.Current is not null || _lastEnded is not { WasListening: true } ended ||
            now - ended.At > ResumeWithin || (ended.Decision & (PauseReasons.AwaitingConsent | PauseReasons.MeetingDeclined)) != 0 ||
            (_policy.Reasons & ~PauseReasons.NoMeeting) != PauseReasons.None)
        {
            _bridgeQuietSince = null;
            return null;
        }

        if (_mics.IsPlayingAudio(ended.App))
        {
            _bridgeQuietSince = null;
            return ended.App;
        }

        _bridgeQuietSince ??= now;
        if (now - _bridgeQuietSince.Value >= QuietEndsBridge)
        {
            _lastEnded = ended with { WasListening = false };    // the call went quiet: it ended; do not start again
            return null;
        }

        return _bridge;                                          // a short silence: keep listening
    }

    /// <summary>Once per call: tell the user it has been waiting for their OK for <see cref="NudgeAfter"/>.</summary>
    private void Nudge(DateTimeOffset now)
    {
        if (!_policy.NeedsConsent)
        {
            return;
        }

        _asked = true;
        if (!_nudged && _meetingSince is { } since && now - since >= NudgeAfter && _detector.Current is { } app)
        {
            _nudged = true;
            Audit?.Invoke("consent_nudged", $"{app.AppName} (pid {app.ProcessId})");
            Notice?.Invoke(this, new SessionNotice(SessionNoticeKind.ConsentWaiting, app.AppName, since, now - since, app.ProcessId));
        }
    }

    /// <summary>
    /// A call that ended while its question was still open, once it can no longer resume (or another call started):
    /// say it was not noted. A question that was never shown (outside work hours, paused) does not count.
    /// </summary>
    private void ReportUnanswered(bool force)
    {
        if (_lastEnded is not { } ended || (!force && _time.GetUtcNow() - ended.At <= ResumeWithin))
        {
            return;
        }

        _lastEnded = null;
        if (ended.Asked && ended.Decision.HasFlag(PauseReasons.AwaitingConsent))
        {
            var length = ended.At - EndDelay - ended.Since;
            Audit?.Invoke("meeting_unanswered", $"{ended.AppName} (pid {ended.ProcessId}), {Math.Max(0, length.TotalMinutes):0} min, nothing noted");
            Notice?.Invoke(this, new SessionNotice(SessionNoticeKind.Unanswered, ended.AppName, ended.Since, length < TimeSpan.Zero ? TimeSpan.Zero : length, ended.ProcessId));
        }
    }

    private string MeetingText() => _detector.Current is { } m ? $"{m.AppName} (pid {m.ProcessId})" : "no meeting app";

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_watchSystem)
        {
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        }

        await _stop.CancelAsync().ConfigureAwait(false);
        if (_loop is not null)
        {
            await _loop.ConfigureAwait(false);
        }

        await StopListenerAsync().ConfigureAwait(false);
        _stop.Dispose();
        _gate.Dispose();
    }

    private async Task SetAsync(PauseReasons reason, bool on)
    {
        _policy.Set(reason, on);
        // Always open and close devices on a thread-pool (MTA) thread. Found live: when a button on the UI
        // (STA) thread started capture, WASAPI streams opened there reported "listening" but delivered no audio.
        await Task.Run(ApplyAsync).ConfigureAwait(false);
    }

    private async Task ApplyAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var app = _detector.Current;
            var should = _policy.ShouldListen;
            var bridge = should ? null : _bridge;                    // the call only, while it has let go of the mic
            var target = should ? app : bridge;
            var callOnly = bridge is not null;
            if (_listener is not null && _listenerCallOnly && should && target is not null && target.CaptureProcessId == _listenerApp?.CaptureProcessId)
            {
                // The mic is back for the same call: add it to the running listener. The call capture keeps going, so
                // the words said at this moment are not cut (restarting both lost the start of a sentence in a test).
                foreach (var capture in _captureFactory(target))
                {
                    if (capture.Source == AudioSourceKind.Call)
                    {
                        await capture.DisposeAsync().ConfigureAwait(false);     // the call is already being heard
                    }
                    else
                    {
                        await _listener.AddAsync(capture, _stop.Token).ConfigureAwait(false);
                    }
                }

                _listenerCallOnly = false;
                _listenerApp = target;
                Audit?.Invoke("call_audio_bridge_ended", "the call took the microphone back (call audio kept running)");
            }

            if (_listener is not null && !_listenerCallOnly && callOnly && bridge!.CaptureProcessId == _listenerApp?.CaptureProcessId)
            {
                // The call let go of the mic: close only the mic, and keep the call capture that is already running
                // (restarting it cut the start of the sentence being said at that moment).
                await _listener.RemoveAsync(AudioSourceKind.Me).ConfigureAwait(false);
                _listenerCallOnly = true;
                Audit?.Invoke("call_audio_bridged", $"{bridge.AppName} (pid {bridge.ProcessId}) let go of the microphone: hearing the call only");
            }

            if (_listener is not null && ((!should && bridge is null) || _listenerCallOnly != callOnly ||
                (_settings.Capture.MeetingAwareOnly && target?.CaptureProcessId != _listenerApp?.CaptureProcessId)))
            {
                var wasBridge = _listenerCallOnly;
                await StopListenerAsync().ConfigureAwait(false);
                if (wasBridge)
                {
                    Audit?.Invoke("call_audio_bridge_ended", should ? "the call took the microphone back" : "the call went quiet or the gap ran out");
                }
            }

            if ((should || bridge is not null) && _listener is null)
            {
                var captures = _captureFactory(target);
                if (callOnly)
                {
                    foreach (var unused in captures.Where(c => c.Source != AudioSourceKind.Call))
                    {
                        await unused.DisposeAsync().ConfigureAwait(false);   // never opened: the microphone stays closed
                    }

                    captures = [.. captures.Where(c => c.Source == AudioSourceKind.Call)];
                }

                if (captures.Count > 0)
                {
                    // Echo cancellation starts once a mic and a call are both captured (also when the mic joins later).
                    var listener = new Listener(captures, _vadFactory, _settings.Capture, _spool) { EchoFactory = EchoFactory };
                    listener.ClipQueued += (s, clip) => ClipQueued?.Invoke(this, clip);
                    await listener.StartAsync(_stop.Token).ConfigureAwait(false);
                    _listener = listener;
                    _listenerApp = target;
                    _listenerCallOnly = callOnly;
                    if (callOnly)
                    {
                        Audit?.Invoke("call_audio_bridged", $"{target!.AppName} (pid {target.ProcessId}) let go of the microphone: hearing the call only");
                    }
                }
            }

            var reason = _listenerCallOnly && _listener is not null ? "the call let go of the microphone: hearing the call only" : _policy.Describe();
            var status = new SessionStatus(_listener is not null, reason, app ?? (_listenerCallOnly ? _listenerApp : null), _policy.NeedsConsent, _meetingSince ?? (_listenerCallOnly ? _lastEnded?.Since : null));
            if (status != _status)
            {
                _status = status;
                StatusChanged?.Invoke(this, status);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task StopListenerAsync()
    {
        var listener = _listener;
        _listener = null;
        _listenerApp = null;
        _listenerCallOnly = false;
        if (listener is not null)
        {
            await listener.DisposeAsync().ConfigureAwait(false);   // flushes open speech, closes devices
        }
    }

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        var locked = e.Reason switch
        {
            SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect => true,
            SessionSwitchReason.SessionUnlock or SessionSwitchReason.ConsoleConnect or SessionSwitchReason.RemoteConnect => false,
            _ => (bool?)null,
        };
        if (locked is { } on)
        {
            _ = SetAsync(PauseReasons.Locked, on);
        }
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend)
        {
            _ = SetAsync(PauseReasons.Asleep, true);
        }
        else if (e.Mode == PowerModes.Resume)
        {
            _ = SetAsync(PauseReasons.Asleep, false);                 // devices are reopened fresh
        }
    }
}
