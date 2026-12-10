using SvaraSaar.Audio;
using SvaraSaar.Core.Meetings;
using SvaraSaar.Core.Model;
using SvaraSaar.Core.Ports;
using SvaraSaar.Core.Settings;
using SvaraSaar.Pipeline;
using ConsentSettings = SvaraSaar.Core.Settings.ConsentSettings;

namespace SvaraSaar.Tests;

internal sealed class FakeMics : IMicUsageSource
{
    public List<CallAppUse> Using { get; } = [];

    /// <summary>Apps (root pids) with an active speaker session.</summary>
    public HashSet<uint> Playing { get; } = [];

    public IReadOnlyList<CallAppUse> CallAppsUsingMic() => [.. Using];

    public bool IsPlayingAudio(CallAppUse app) => Playing.Contains(app.ProcessId);
}

internal sealed class FakeCapture(AudioSourceKind source, string target) : IAudioCapture
{
    public event EventHandler<AudioChunk>? AudioAvailable;

    public AudioSourceKind Source => source;

    public string Target => target;

    public CaptureState State { get; private set; } = CaptureState.Stopped;

    public string? DeviceName => target;

    public float Level => 0;

    public bool Disposed { get; private set; }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        State = CaptureState.Listening;
        return Task.CompletedTask;
    }

    public Task SetPausedAsync(bool paused)
    {
        State = paused ? CaptureState.Paused : CaptureState.Listening;
        return Task.CompletedTask;
    }

    public void Speak(float[] samples, DateTimeOffset at) => AudioAvailable?.Invoke(this, new AudioChunk(source, samples, at));

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        State = CaptureState.Stopped;
        return ValueTask.CompletedTask;
    }
}

public sealed class SessionTests : IAsyncDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "svarasaar-tests-" + Guid.NewGuid().ToString("N"));
    private readonly FakeMics _mics = new();
    private readonly ManualClock _clock = new(new DateTimeOffset(2026, 11, 9, 10, 0, 0, TimeSpan.Zero));
    private readonly List<FakeCapture> _made = [];
    private readonly List<string> _audit = [];
    private MeetingAwareSession _session;

    public SessionTests()
    {
        // Most tests check listening itself, so the consent prompt is off; the consent tests turn it on.
        _session = NewSession(askConsent: false);
    }

    private MeetingAwareSession NewSession(bool askConsent)
    {
        var settings = new SvaraSaarSettings
        {
            Schedule = new ScheduleSettings { WorkHours = new TimeWindow(new TimeOnly(0, 0), new TimeOnly(0, 0), Enabled: false) },
            Consent = new ConsentSettings { AskEachMeeting = askConsent },
        };
        return new MeetingAwareSession(settings, new ClipSpool(_dir), () => new LoudnessVad(), _mics, app =>
        {
            FakeCapture[] captures = [new(AudioSourceKind.Me, "mic"), new(AudioSourceKind.Call, app?.AppName ?? "speakers")];
            _made.AddRange(captures);
            return captures;
        }, _clock, watchSystemEvents: false)
        {
            Audit = (kind, _) => _audit.Add(kind),
        };
    }

    public async ValueTask DisposeAsync()
    {
        await _session.DisposeAsync();
        Directory.Delete(_dir, recursive: true);
    }

    private async Task Tick(double seconds)
    {
        _clock.Now = _clock.Now.AddSeconds(seconds);
        await _session.TickAsync();
    }

    [Fact]
    public async Task With_consent_on_nothing_is_captured_until_the_user_says_yes()
    {
        await _session.DisposeAsync();
        _session = NewSession(askConsent: true);
        _mics.Using.Add(new CallAppUse(42, "zoom"));
        await Tick(0);
        await Tick(2);

        Assert.False(_session.Status.Listening);
        Assert.True(_session.Status.NeedsConsent);
        Assert.Equal("waiting for your OK to take notes", _session.Status.Reason);
        Assert.Empty(_made);                                       // no device opened

        await _session.ConfirmConsentAsync();
        Assert.True(_session.Status.Listening);
        Assert.False(_session.Status.NeedsConsent);
        Assert.Equal(2, _made.Count);

        _mics.Using.Clear();
        await Tick(25);                                            // call ends
        _mics.Using.Add(new CallAppUse(43, "zoom"));
        await Tick(1);
        await Tick(2);
        Assert.True(_session.Status.NeedsConsent);                 // the next call asks again
        Assert.Equal(["meeting_started", "consent_given", "meeting_ended", "meeting_started"], _audit);
    }

    private async Task MicDropsFor(double seconds, uint pid, string app)
    {
        _mics.Using.Clear();
        await Tick(21);                                            // the detector ends the meeting after 20 s
        await Tick(seconds - 21);
        _mics.Using.Add(new CallAppUse(pid, app));
        await Tick(1);
        await Tick(2);
    }

    [Fact]
    public async Task A_call_that_takes_the_mic_back_soon_is_the_same_meeting_and_keeps_the_yes()
    {
        await _session.DisposeAsync();
        _session = NewSession(askConsent: true);
        _mics.Using.Add(new CallAppUse(2752, "zen"));
        await Tick(0);
        await Tick(2);
        var since = _session.Status.MeetingSince;
        await _session.ConfirmConsentAsync();

        await MicDropsFor(25 + 140, 2752, "zen");                  // the browser let go of the mic for ~2.5 min (live, 12 Nov)
        Assert.True(_session.Status.Listening);
        Assert.False(_session.Status.NeedsConsent);
        Assert.Equal(since, _session.Status.MeetingSince);
        Assert.Equal(["meeting_started", "consent_given", "meeting_ended", "meeting_resumed"], _audit);
    }

    [Fact]
    public async Task A_resumed_call_keeps_a_no_and_an_unanswered_prompt()
    {
        await _session.DisposeAsync();
        _session = NewSession(askConsent: true);
        _mics.Using.Add(new CallAppUse(7, "ms-teams"));
        await Tick(0);
        await Tick(2);
        await MicDropsFor(30, 7, "ms-teams");                      // not answered yet: still asking, once
        Assert.True(_session.Status.NeedsConsent);

        await _session.DeclineMeetingAsync();
        await MicDropsFor(30, 7, "ms-teams");
        Assert.False(_session.Status.Listening);
        Assert.False(_session.Status.NeedsConsent);
        Assert.Equal("not taking notes in this meeting", _session.Status.Reason);
        Assert.Empty(_made);
    }

    [Fact]
    public async Task A_later_call_or_another_process_asks_again()
    {
        await _session.DisposeAsync();
        _session = NewSession(askConsent: true);
        _mics.Using.Add(new CallAppUse(7, "ms-teams"));
        await Tick(0);
        await Tick(2);
        await _session.ConfirmConsentAsync();

        await MicDropsFor(20 + MeetingAwareSession.ResumeWithin.TotalSeconds + 5, 7, "ms-teams");
        Assert.True(_session.Status.NeedsConsent);                 // too long ago: a new meeting
        Assert.Equal("meeting_started", _audit[^1]);

        await _session.ConfirmConsentAsync();
        await MicDropsFor(25, 8, "ms-teams");                      // a different process: a new meeting
        Assert.True(_session.Status.NeedsConsent);
    }

    private List<SessionNotice> AskingSession()
    {
        var notices = new List<SessionNotice>();
        _session = NewSession(askConsent: true);
        _session.Notice += (_, n) => notices.Add(n);
        return notices;
    }

    [Fact]
    public async Task An_unanswered_call_is_nudged_once_after_30_seconds()
    {
        await _session.DisposeAsync();
        var notices = AskingSession();
        _mics.Using.Add(new CallAppUse(848, "brave"));
        await Tick(0);
        await Tick(2);
        await Tick(20);
        Assert.Empty(notices);
        await Tick(10);                                            // 31 s since the call started
        await Tick(60);
        var nudge = Assert.Single(notices);
        Assert.Equal(SessionNoticeKind.ConsentWaiting, nudge.Kind);
        Assert.Equal("Brave call: take notes?", nudge.Text(TimeZoneInfo.Utc).Title);
        Assert.Contains("consent_nudged", _audit);

        await MicDropsFor(40, 848, "brave");                       // the same call coming back is not nudged again
        Assert.Single(notices);
    }

    [Fact]
    public async Task A_call_that_ends_unanswered_is_reported_once_it_cannot_resume()
    {
        await _session.DisposeAsync();
        var notices = AskingSession();
        _mics.Using.Add(new CallAppUse(848, "brave"));
        await Tick(0);
        await Tick(1);                                             // started at 10:00:00 (UTC)
        for (var i = 0; i < 6; i++)
        {
            await Tick(10);
        }

        _mics.Using.Clear();
        await Tick(21);                                            // ended; it could still resume
        Assert.DoesNotContain(notices, n => n.Kind == SessionNoticeKind.Unanswered);
        await Tick(MeetingAwareSession.ResumeWithin.TotalSeconds + 1);
        var missed = Assert.Single(notices, n => n.Kind == SessionNoticeKind.Unanswered);
        Assert.Equal(1, Math.Round(missed.Length.TotalMinutes));
        var (title, message) = missed.Text(TimeZoneInfo.Utc);
        Assert.Equal("Brave call was not noted", title);
        Assert.Contains("The call from 10:00 (1 min) ended before anyone said OK", message, StringComparison.Ordinal);
        Assert.Equal("meeting_unanswered", _audit[^1]);

        await Tick(60);
        Assert.Single(notices, n => n.Kind == SessionNoticeKind.Unanswered);   // once
    }

    [Fact]
    public async Task A_call_answered_declined_or_never_asked_is_not_reported()
    {
        await _session.DisposeAsync();
        var notices = AskingSession();
        foreach (var answer in new Func<Task>[] { _session.ConfirmConsentAsync, _session.DeclineMeetingAsync })
        {
            _mics.Using.Add(new CallAppUse(7, "ms-teams"));
            await Tick(1);
            await Tick(2);
            await answer();
            _mics.Using.Clear();
            await Tick(21);
            await Tick(MeetingAwareSession.ResumeWithin.TotalSeconds + 1);
        }

        await _session.SetManualPauseAsync(true);                  // paused: the question is never shown
        _mics.Using.Add(new CallAppUse(9, "zoom"));
        await Tick(1);
        await Tick(60);
        _mics.Using.Clear();
        await Tick(21);
        await Tick(MeetingAwareSession.ResumeWithin.TotalSeconds + 1);
        Assert.Empty(notices);
    }

    [Fact]
    public async Task A_new_call_right_after_an_unanswered_one_reports_the_first()
    {
        await _session.DisposeAsync();
        var notices = AskingSession();
        _mics.Using.Add(new CallAppUse(7, "ms-teams"));
        await Tick(1);
        await Tick(2);
        _mics.Using.Clear();
        await Tick(21);
        _mics.Using.Add(new CallAppUse(9, "zoom"));                // a different app within 3 minutes
        await Tick(1);
        await Tick(2);
        Assert.Contains(notices, n => n.Kind == SessionNoticeKind.Unanswered && n.AppName == "ms-teams");
        Assert.True(_session.Status.NeedsConsent);
    }

    private async Task StartAnsweredCall(uint pid, string app)
    {
        _mics.Using.Add(new CallAppUse(pid, app));
        _mics.Playing.Add(pid);
        await Tick(0);
        await Tick(2);
        await _session.ConfirmConsentAsync();
        Assert.True(_session.Status.Listening);
    }

    [Fact]
    public async Task During_a_mic_drop_the_call_is_still_heard_without_the_microphone()
    {
        await _session.DisposeAsync();
        _session = NewSession(askConsent: true);
        await StartAnsweredCall(2752, "zen");
        Assert.Equal(["mic", "zen"], _made.Select(c => c.Target));

        _mics.Using.Clear();                                       // the browser lets go of the mic, the call plays on
        await Tick(21);
        Assert.True(_session.Status.Listening);
        Assert.Equal("the call let go of the microphone: hearing the call only", _session.Status.Reason);
        var bridge = _session.Captures.Single();
        Assert.Equal(AudioSourceKind.Call, bridge.Source);         // only the call's audio
        Assert.Same(_made[1], bridge);                             // the call capture already running: not restarted
        Assert.Equal(2, _made.Count);                              // nothing new opened
        Assert.True(_made[0].Disposed && _made[0].State == CaptureState.Stopped);   // the mic was closed
        Assert.Contains("call_audio_bridged", _audit);

        await Tick(60);                                            // still in the gap
        Assert.True(_session.Status.Listening);
        _mics.Using.Add(new CallAppUse(2752, "zen"));              // the mic comes back: the full call again
        await Tick(1);
        await Tick(2);
        Assert.Equal(2, _session.Captures.Count);
        Assert.Contains("call_audio_bridge_ended", _audit);
        Assert.Contains("meeting_resumed", _audit);

        // The call capture of the gap kept running (no restart, so no words cut); the mic joined it.
        Assert.Same(bridge, _session.Captures.Single(c => c.Source == AudioSourceKind.Call));
        Assert.False(((FakeCapture)bridge).Disposed);
        Assert.Equal(CaptureState.Listening, _session.Captures.Single(c => c.Source == AudioSourceKind.Me).State);
        var spareCall = _made[^1];                                 // made for the switch, never opened
        Assert.Equal((AudioSourceKind.Call, true, CaptureState.Stopped), (spareCall.Source, spareCall.Disposed, spareCall.State));
    }

    [Fact]
    public async Task A_sentence_on_the_call_is_one_clip_even_when_the_mic_joins_in_the_middle()
    {
        var spool = new ClipSpool(Path.Combine(_dir, "join"));
        var call = new FakeCapture(AudioSourceKind.Call, "zen");
        var clips = new List<QueuedClip>();
        var listener = new Listener([call], () => new LoudnessVad(), new CaptureSettings(), spool);
        listener.ClipQueued += (_, c) => clips.Add(c);
        await listener.StartAsync(CancellationToken.None);
        var t = new DateTimeOffset(2026, 11, 27, 10, 0, 0, TimeSpan.Zero);
        float[] speech = [.. Enumerable.Repeat(0.3f, 16000)];      // 1 s of "speech"

        call.Speak(speech, t.AddSeconds(1));                       // "Server ka disk ..."
        var mic = new FakeCapture(AudioSourceKind.Me, "mic");
        await listener.AddAsync(mic, CancellationToken.None);      // the mic comes back mid-sentence
        call.Speak(speech, t.AddSeconds(2));                       // "... full ho gaya tha"
        Assert.Empty(clips);                                       // still one open sentence

        await listener.DisposeAsync();
        var clip = Assert.Single(clips);
        Assert.Equal(AudioSourceKind.Call, clip.Source);
        Assert.True(clip.End - clip.Start >= TimeSpan.FromSeconds(1.9));   // both halves in one clip
        Assert.Equal(CaptureState.Stopped, mic.State);              // the mic was started, then closed with the listener
        Assert.True(mic.Disposed);
    }

    [Fact]
    public async Task The_call_only_capture_stops_when_the_call_goes_quiet_or_the_gap_runs_out()
    {
        await _session.DisposeAsync();
        _session = NewSession(askConsent: true);
        await StartAnsweredCall(7, "ms-teams");
        _mics.Using.Clear();
        await Tick(21);
        Assert.True(_session.Status.Listening);

        _mics.Playing.Clear();                                     // the call really ended: silence
        await Tick(5);                                             // first silent check
        Assert.True(_session.Status.Listening);
        await Tick(5);                                             // 5 s of silence: a pause between words is fine
        Assert.True(_session.Status.Listening);
        await Tick(5);                                             // 10 s: the call is over
        Assert.False(_session.Status.Listening);
        _mics.Playing.Add(7);                                      // a video in the same app afterwards is not heard
        await Tick(5);
        Assert.False(_session.Status.Listening);

        await _session.DisposeAsync();
        _session = NewSession(askConsent: true);
        await StartAnsweredCall(8, "zoom");
        _mics.Using.Clear();
        await Tick(21);
        await Tick(MeetingAwareSession.ResumeWithin.TotalSeconds + 1);
        Assert.False(_session.Status.Listening);                   // over three minutes: the call is over
    }

    [Fact]
    public async Task No_call_only_capture_without_a_yes_or_while_paused()
    {
        await _session.DisposeAsync();
        _session = NewSession(askConsent: true);
        _mics.Using.Add(new CallAppUse(7, "ms-teams"));            // never answered
        _mics.Playing.Add(7);
        await Tick(0);
        await Tick(2);
        _mics.Using.Clear();
        await Tick(21);
        Assert.False(_session.Status.Listening);

        await _session.DisposeAsync();
        _session = NewSession(askConsent: true);
        await StartAnsweredCall(9, "zoom");
        await _session.SetManualPauseAsync(true);                  // paused by the user
        _mics.Using.Clear();
        await Tick(21);
        Assert.False(_session.Status.Listening);
        Assert.Empty(_session.Captures);
    }

    [Fact]
    public async Task Capture_moves_to_the_audio_process_when_it_appears()
    {
        _mics.Using.Add(new CallAppUse(10, "ms-teams"));
        await Tick(0);
        await Tick(1);
        Assert.Equal(["mic", "ms-teams"], _made.Select(c => c.Target));
        _mics.Using[0] = new CallAppUse(10, "ms-teams", 12);       // the call's audio starts in a helper process
        await Tick(1);
        Assert.True(_session.Status.Listening);
        Assert.Equal(4, _made.Count);                              // reopened on the right process
        Assert.True(_made[0].Disposed && _made[1].Disposed);
    }

    [Fact]
    public async Task Not_this_meeting_keeps_devices_closed_until_the_call_ends()
    {
        await _session.DisposeAsync();
        _session = NewSession(askConsent: true);
        _mics.Using.Add(new CallAppUse(7, "ms-teams"));
        await Tick(0);
        await Tick(2);
        await _session.DeclineMeetingAsync();

        Assert.False(_session.Status.Listening);
        Assert.False(_session.Status.NeedsConsent);
        Assert.Equal("not taking notes in this meeting", _session.Status.Reason);
        await Tick(5);
        Assert.Empty(_made);
        Assert.Contains("consent_declined", _audit);
    }

    [Fact]
    public async Task Devices_open_only_during_a_call_and_capture_that_app()
    {
        var events = new List<MeetingEvent>();
        _session.Meeting += (_, e) => events.Add(e);

        await Tick(0);
        Assert.False(_session.Status.Listening);
        Assert.Equal("waiting for a call", _session.Status.Reason);
        Assert.Empty(_made);

        _mics.Using.Add(new CallAppUse(42, "zoom"));
        await Tick(2);
        await Tick(2);
        Assert.True(_session.Status.Listening);
        Assert.Equal(["mic", "zoom"], _made.Select(c => c.Target));
        Assert.All(_made, c => Assert.Equal(CaptureState.Listening, c.State));

        _mics.Using.Clear();
        await Tick(10);
        Assert.True(_session.Status.Listening);                    // grace time
        await Tick(12);
        Assert.False(_session.Status.Listening);
        Assert.All(_made, c => Assert.True(c.Disposed));           // devices closed: mic indicator off
        Assert.Collection(events, e => Assert.IsType<MeetingStarted>(e), e => Assert.IsType<MeetingEnded>(e));
    }

    [Fact]
    public async Task Private_mode_closes_devices_mid_call_and_resumes_after()
    {
        _mics.Using.Add(new CallAppUse(7, "ms-teams"));
        await Tick(0);
        await Tick(3);
        Assert.True(_session.Status.Listening);

        await _session.SetPrivateAsync(true);
        Assert.False(_session.Status.Listening);
        Assert.Equal("private mode", _session.Status.Reason);
        Assert.All(_made, c => Assert.True(c.Disposed));

        await _session.SetPrivateAsync(false);
        Assert.True(_session.Status.Listening);
        Assert.Equal(4, _made.Count);                               // fresh devices
        Assert.Equal(new CallAppUse(7, "ms-teams"), _session.Status.Meeting);
    }
}
