using Microsoft.Data.Sqlite;
using Microsoft.Win32;
using SvaraSaar.Audio;
using SvaraSaar.Core;
using SvaraSaar.Core.Model;
using SvaraSaar.Core.Ports;
using SvaraSaar.Core.Settings;
using SvaraSaar.Data;
using SvaraSaar.Pipeline;
using SvaraSaar.Speech;

namespace SvaraSaar.Tests;

public sealed class ReliabilityTests : IDisposable
{
    private const string TestRunKey = @"Software\SvaraSaar.Tests\Run";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "svarasaar-tests-" + Guid.NewGuid().ToString("N"));

    public ReliabilityTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        Registry.CurrentUser.DeleteSubKeyTree(@"Software\SvaraSaar.Tests", throwOnMissingSubKey: false);
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    [Theory]
    [InlineData(true, false, false, BatteryPolicy.OnBattery)]   // battery, local engine: wait
    [InlineData(true, true, false, null)]                        // on the charger
    [InlineData(true, false, true, null)]                        // the cloud does the work
    [InlineData(false, false, false, null)]                      // the user turned waiting off
    public void Battery_rule(bool defer, bool onAc, bool cloud, string? expected) =>
        Assert.Equal(expected, BatteryPolicy.HoldReason(defer, new PowerState(onAc, 40, false), cloud));

    [Fact]
    public void Power_status_reads_without_failing()
    {
        var p = PowerStatus.Read();
        Assert.True(p.BatteryPercent is null or (>= 0 and <= 100));
    }

    [Fact]
    public async Task Held_worker_leaves_clips_safely_in_the_spool()
    {
        using var db = SvaraSaarDatabase.Open(Path.Combine(_dir, "r.db"), "k");
        var spool = new ClipSpool(Path.Combine(_dir, "q"));
        var t = DateTimeOffset.UtcNow;
        spool.Enqueue(new Utterance(AudioSourceKind.Me, t, t.AddSeconds(1), new float[16000]));
        var engine = new FakeEngine("fake", false, () => new TranscriptionResult([new TranscribedSegment(0, 1, "hello there", -0.1, 0.01)], "en", "fake"));
        using var worker = new TranscriptionWorker(spool, new SpeechRouter(engine, null, new SpeechSettings()), new ConversationStore(db, new ConversationSettings()))
        {
            HoldReason = () => BatteryPolicy.OnBattery,
        };
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1.5));
        await worker.RunAsync(cts.Token);

        Assert.Equal(0, engine.Calls);
        Assert.Equal(1, spool.Count);
        Assert.Equal(BatteryPolicy.OnBattery, worker.Held);
    }

    private const string TestApprovedKey = @"Software\SvaraSaar.Tests\StartupApproved\Run";

    [Fact]
    public void Login_startup_writes_and_removes_the_run_value_and_its_enabled_flag()
    {
        var login = new LoginStartup(TestRunKey, approvedKeyPath: TestApprovedKey);
        Assert.False(login.IsEnabled);
        login.Enable(@"C:\Apps\SvaraSaar\SvaraSaar.exe");
        Assert.True(login.IsEnabled);
        Assert.Equal("\"C:\\Apps\\SvaraSaar\\SvaraSaar.exe\" --background", login.Command);
        using (var approved = Registry.CurrentUser.OpenSubKey(TestApprovedKey))
        {
            Assert.Equal(new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, approved!.GetValue("SvaraSaar"));   // as Task Manager's Enable
        }

        login.Disable();
        Assert.False(login.IsEnabled);
        Assert.Null(Registry.CurrentUser.OpenSubKey(TestApprovedKey)!.GetValue("SvaraSaar"));
        login.Disable();                                             // twice is fine
    }

    [Fact]
    public void An_old_run_value_without_a_flag_is_repaired_once_but_a_Task_Manager_choice_is_kept()
    {
        var login = new LoginStartup(TestRunKey, approvedKeyPath: TestApprovedKey);
        Assert.False(login.RepairApproval());                        // nothing turned on: nothing to repair
        using (var run = Registry.CurrentUser.CreateSubKey(TestRunKey, writable: true))
        {
            run.SetValue("SvaraSaar", "\"C:\\Apps\\SvaraSaar.exe\" --background");     // what SvaraSaar 0.3.6 wrote
        }

        Assert.True(login.RepairApproval());
        Assert.False(login.RepairApproval());                        // once
        using (var approved = Registry.CurrentUser.CreateSubKey(TestApprovedKey, writable: true))
        {
            approved.SetValue("SvaraSaar", new byte[] { 3, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8 }, RegistryValueKind.Binary);
        }

        Assert.False(login.RepairApproval());                        // turned off in Task Manager: left off
        Assert.True(login.TurnedOffInWindows);
    }

    [Fact]
    public void Turned_off_in_Task_Manager_counts_as_off_until_turned_on_again_in_SvaraSaar()
    {
        var login = new LoginStartup(TestRunKey, approvedKeyPath: TestApprovedKey);
        login.Enable(@"C:\Apps\SvaraSaar\SvaraSaar.exe");
        using (var approved = Registry.CurrentUser.CreateSubKey(TestApprovedKey, writable: true))
        {
            // Task Manager's Disable: state 3 and the time it was turned off.
            approved.SetValue("SvaraSaar", new byte[] { 3, 0, 0, 0, 0x02, 0x20, 0x5D, 0x52, 0xD7, 0x7C, 0xDD, 0x01 }, RegistryValueKind.Binary);
        }

        Assert.True(login.TurnedOffInWindows);
        Assert.False(login.IsEnabled);                               // the Run value is still there, but Windows will not start it
        login.Enable(@"C:\Apps\SvaraSaar\SvaraSaar.exe");            // the user turns it on again in SvaraSaar
        Assert.True(login.IsEnabled);
    }

    [Fact]
    public void Interrupted_note_making_is_retried_after_a_crash()
    {
        using var db = SvaraSaarDatabase.Open(Path.Combine(_dir, "c.db"), "k");
        var store = new ConversationStore(db, new ConversationSettings());
        var t = DateTimeOffset.UtcNow.AddHours(-1);
        var id = store.AddSegment(new NewSegment(t, t.AddSeconds(3), AudioSourceKind.Me, "kal tak deploy kar dena")).ConversationId;
        store.SetStatus(id, ConversationStatus.Processing);

        Assert.Equal(1, store.RecoverInterrupted());
        Assert.Equal(ConversationStatus.Ended, store.GetConversation(id)!.Status);
        Assert.Contains(store.AwaitingNotes(), c => c.Id == id);
    }

    [Fact]
    public void Error_log_rotates_and_never_throws()
    {
        var logs = Path.Combine(_dir, "logs");
        AppLog.Start(logs);
        var big = new string('x', 10_000);
        for (var i = 0; i < 120; i++)
        {
            AppLog.Info(big);
        }

        AppLog.Error("boom", new InvalidOperationException("test"));
        Assert.True(File.Exists(Path.Combine(logs, "svarasaar.log.1")));
        Assert.True(new FileInfo(Path.Combine(logs, "svarasaar.log")).Length < 1_100_000);
        Assert.Contains("InvalidOperationException", File.ReadAllText(Path.Combine(logs, "svarasaar.log")), StringComparison.Ordinal);
    }
}
