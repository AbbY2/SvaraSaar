using SvaraSaar.Audio;
using SvaraSaar.Core.Meetings;

namespace SvaraSaar.Tests;

public class MeetingTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 9, 10, 0, 0, TimeSpan.Zero);
    private static readonly CallAppUse Teams = new(100, "ms-teams");
    private static readonly CallAppUse Zoom = new(200, "zoom");

    [Fact]
    public void Meeting_starts_after_the_app_holds_the_mic_and_ends_after_the_grace_time()
    {
        var d = new MeetingDetector(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(20));
        Assert.Null(d.Update([Teams], T0));
        var started = Assert.IsType<MeetingStarted>(d.Update([Teams], T0.AddSeconds(2)));
        Assert.Equal(Teams, started.App);
        Assert.Equal(T0, started.At);

        Assert.Null(d.Update([], T0.AddSeconds(15)));                     // mic released for 13 s
        Assert.Null(d.Update([Teams], T0.AddSeconds(18)));                // back: same meeting
        Assert.Null(d.Update([], T0.AddSeconds(30)));
        var ended = Assert.IsType<MeetingEnded>(d.Update([], T0.AddSeconds(40)));
        Assert.Equal(TimeSpan.FromSeconds(18), ended.Duration);
        Assert.Null(d.Current);
    }

    [Fact]
    public void A_quick_mic_test_is_not_a_meeting_and_the_first_app_wins()
    {
        var d = new MeetingDetector(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(20));
        Assert.Null(d.Update([Zoom], T0));
        Assert.Null(d.Update([], T0.AddSeconds(1)));                      // released before 2 s
        Assert.Null(d.Update([Teams, Zoom], T0.AddSeconds(3)));
        Assert.Equal(Teams, Assert.IsType<MeetingStarted>(d.Update([Teams, Zoom], T0.AddSeconds(6))).App);
        Assert.Null(d.Update([Zoom], T0.AddSeconds(10)));                 // Teams gone but grace time not over
    }

    [Fact]
    public void Policy_reports_the_most_important_reason()
    {
        var p = new ListeningPolicy();
        Assert.True(p.ShouldListen);
        Assert.True(p.Set(PauseReasons.NoMeeting, true));
        Assert.Equal("waiting for a call", p.Describe());
        Assert.False(p.SetSchedule("lunch break"));                       // still off, no change
        Assert.Equal("lunch break", p.Describe());
        p.Set(PauseReasons.Locked, true);
        Assert.Equal("screen locked", p.Describe());
        p.Set(PauseReasons.Private, true);
        Assert.Equal("private mode", p.Describe());
        p.Set(PauseReasons.Private, false);
        p.Set(PauseReasons.Locked, false);
        p.SetSchedule(null);
        Assert.True(p.Set(PauseReasons.NoMeeting, false));
        Assert.Equal("listening", p.Describe());
    }

    [Fact]
    public void Call_app_root_walks_up_from_helper_processes()
    {
        var table = new Dictionary<uint, ProcessRow>
        {
            [1] = new(1, 0, "explorer"),
            [10] = new(10, 1, "ms-teams"),
            [11] = new(11, 10, "msedgewebview2"),
            [12] = new(12, 11, "msedgewebview2"),
            [20] = new(20, 1, "chrome"),
            [21] = new(21, 20, "chrome"),
            [30] = new(30, 1, "obs64"),
        };
        string[] apps = ["ms-teams", "chrome"];
        Assert.Equal(10u, ProcessTree.CallAppRoot(12, table, apps)?.ProcessId);   // webview helper -> Teams
        Assert.Equal(20u, ProcessTree.CallAppRoot(21, table, apps)?.ProcessId);   // audio service -> browser
        Assert.Null(ProcessTree.CallAppRoot(30, table, apps));                     // not a call app
        Assert.Null(ProcessTree.CallAppRoot(999, table, apps));
    }

    [Fact]
    public void Capture_targets_the_process_that_plays_audio_inside_the_app()
    {
        // Found live: Windows' "process tree" loopback on the app root was silent for a grandchild that played the audio.
        var table = new Dictionary<uint, ProcessRow>
        {
            [1] = new(1, 0, "explorer"),
            [10] = new(10, 1, "ms-teams"),
            [11] = new(11, 10, "msedgewebview2"),
            [12] = new(12, 11, "msedgewebview2"),
            [20] = new(20, 1, "spotify"),
        };
        AudioApp[] playing =
        [
            new(20, "spotify", "", true, "Speakers"),          // not part of the call app
            new(12, "msedgewebview2", "", false, "Speakers"),
            new(11, "msedgewebview2", "", true, "Speakers"),
        ];
        Assert.True(ProcessTree.IsInTree(12, 10, table));
        Assert.False(ProcessTree.IsInTree(20, 10, table));
        Assert.Equal(11u, MicUsageProbe.AudioProcessIn(10, playing, table));     // active session wins
        Assert.Null(MicUsageProbe.AudioProcessIn(10, [], table));
        Assert.Equal(11u, new CallAppUse(10, "ms-teams", 11).CaptureProcessId);
        Assert.Equal(10u, new CallAppUse(10, "ms-teams").CaptureProcessId);
    }

    [Fact]
    public void Detector_follows_the_audio_process_once_it_appears()
    {
        var d = new MeetingDetector(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(20));
        d.Update([new CallAppUse(10, "ms-teams")], T0);
        d.Update([new CallAppUse(10, "ms-teams")], T0.AddSeconds(1));
        Assert.Equal(10u, d.Current!.CaptureProcessId);
        Assert.Null(d.Update([new CallAppUse(10, "ms-teams", 12)], T0.AddSeconds(2)));   // same meeting, no new event
        Assert.Equal(12u, d.Current!.CaptureProcessId);
    }

    [Fact]
    public void Snapshot_includes_this_process_with_its_parent()
    {
        var table = ProcessTree.Snapshot();
        var me = table[(uint)Environment.ProcessId];
        Assert.Equal(System.Diagnostics.Process.GetCurrentProcess().ProcessName.ToLowerInvariant(), me.Name);
        Assert.NotEqual(0u, me.ParentId);
    }
}
