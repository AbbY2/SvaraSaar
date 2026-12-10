namespace SvaraSaar.Core.Meetings;

/// <summary>
/// A call app (its root process) that is using the microphone, and the process inside it that plays the
/// call's audio, when known. Capture targets <see cref="AudioProcessId"/>: Windows' "process tree" loopback
/// did not include a grandchild in a live test, and call apps play audio from helper processes.
/// </summary>
public sealed record CallAppUse(uint ProcessId, string AppName, uint? AudioProcessId = null)
{
    /// <summary>The process to capture: the one playing audio, else the app itself.</summary>
    public uint CaptureProcessId => AudioProcessId ?? ProcessId;
}

/// <summary>Tells the detector which call apps use a microphone right now.</summary>
public interface IMicUsageSource
{
    IReadOnlyList<CallAppUse> CallAppsUsingMic();

    /// <summary>True while the app (or a process in its tree) has an active speaker session: the call is still playing.</summary>
    bool IsPlayingAudio(CallAppUse app) => false;
}

public abstract record MeetingEvent(CallAppUse App, DateTimeOffset At);

public sealed record MeetingStarted(CallAppUse App, DateTimeOffset At) : MeetingEvent(App, At);

public sealed record MeetingEnded(CallAppUse App, DateTimeOffset At, TimeSpan Duration) : MeetingEvent(App, At);

/// <summary>
/// Turns repeated "who uses the mic" checks into meeting start and end. A meeting starts once the same
/// call app has held the mic for <c>startAfter</c> (ignores a quick mic test), and ends only after the app
/// has released it for <c>endAfter</c> (survives a device switch or a call being moved between windows).
/// Muting inside Teams or Zoom keeps their microphone stream open, so a muted call keeps the meeting on.
/// </summary>
public sealed class MeetingDetector(TimeSpan startAfter, TimeSpan endAfter)
{
    private CallAppUse? _candidate;
    private DateTimeOffset _candidateSince;
    private DateTimeOffset _startedAt;
    private DateTimeOffset _lastSeen;

    public MeetingDetector()
        : this(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(20))
    {
    }

    /// <summary>The app whose meeting is in progress, or null.</summary>
    public CallAppUse? Current { get; private set; }

    public MeetingEvent? Update(IReadOnlyList<CallAppUse> usingMic, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(usingMic);
        if (Current is { } current)
        {
            if (usingMic.FirstOrDefault(a => a.ProcessId == current.ProcessId) is { } still)
            {
                _lastSeen = now;
                if (still.AudioProcessId is not null)
                {
                    Current = still;   // the app's audio process can appear (or change) after the call starts
                }

                return null;
            }

            if (now - _lastSeen < endAfter)
            {
                return null;
            }

            Current = null;
            _candidate = null;
            return new MeetingEnded(current, now, _lastSeen - _startedAt);
        }

        var first = usingMic.Count > 0 ? usingMic[0] : null;
        if (first is null)
        {
            _candidate = null;
            return null;
        }

        if (_candidate?.ProcessId != first.ProcessId)
        {
            _candidate = first;
            _candidateSince = now;
        }

        if (now - _candidateSince < startAfter)
        {
            return null;
        }

        Current = first;
        _startedAt = _candidateSince;
        _lastSeen = now;
        return new MeetingStarted(first, _candidateSince);
    }
}
