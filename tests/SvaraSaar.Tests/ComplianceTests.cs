using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using SvaraSaar.Core.Model;
using SvaraSaar.Core.Settings;
using SvaraSaar.Data;

namespace SvaraSaar.Tests;

/// <summary>Compliance mode (v2): audit triggers, the locked transcript, the hash chain and tamper detection.</summary>
public sealed class ComplianceTests : IDisposable
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.CreateCustomTimeZone("IST", TimeSpan.FromHours(5.5), "IST", "IST");
    private static readonly DateTimeOffset T0 = new(2026, 11, 9, 11, 0, 0, TimeSpan.FromHours(5.5));

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "svarasaar-tests-" + Guid.NewGuid().ToString("N"));
    private readonly SqliteConnection _db;
    private readonly ConversationStore _conversations;
    private readonly NotesStore _notes;
    private readonly ComplianceLedger _ledger;

    public ComplianceTests()
    {
        Directory.CreateDirectory(_dir);
        _db = SvaraSaarDatabase.Open(Path.Combine(_dir, "c.db"), "k");
        _conversations = new ConversationStore(_db, new ConversationSettings(), Zone);
        _notes = new NotesStore(_db);
        _ledger = new ComplianceLedger(_db);
    }

    public void Dispose()
    {
        _db.Dispose();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    private long Line(string text, int second = 0) =>
        _conversations.AddSegment(new NewSegment(T0.AddSeconds(second), T0.AddSeconds(second + 5), AudioSourceKind.Call, text)).Id;

    private Todo Todo(string title) =>
        _notes.AddTodo(new Todo(0, new DateOnly(2026, 11, 9), title, "", TodoKind.Other, "P1", "me", null, "CRM", TodoStatus.Open));

    private void Sql(string sql)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    [Fact]
    public void Nothing_is_recorded_while_compliance_mode_is_off()
    {
        Line("pehli line");
        Todo("Fix it");
        Assert.False(_ledger.Enabled);
        Assert.Equal(0, _ledger.Status().Records);
    }

    [Fact]
    public void Every_change_is_recorded_and_sealed()
    {
        _ledger.SetEnabled(true);
        var line = Line("invoice API timeout ho raha hai");
        var todo = Todo("Raise the gateway timeout");
        _notes.UpdateTodo(todo.Id, new TodoChange(Status: TodoStatus.Done), "done", byUser: true);
        _conversations.DeleteTranscript(_conversations.GetConversation(_conversations.LatestLines(1)[0].ConversationId)!.Id);

        Assert.Equal(4, _ledger.Seal());                      // turned_on was sealed by SetEnabled; 4 more now
        var trail = _ledger.Recent();
        Assert.Equal(["turned_on", "insert", "insert", "update", "delete"], trail.Reverse().Select(e => e.Action));
        var update = trail.Single(e => e.Action == "update");
        Assert.Equal("open", JsonNode.Parse(update.OldJson!)!["status"]!.GetValue<string>());
        Assert.Equal("done", JsonNode.Parse(update.NewJson!)!["status"]!.GetValue<string>());
        var deleted = trail.Single(e => e.Action == "delete");
        Assert.Equal(line, deleted.RowId);
        Assert.Contains("invoice API timeout", deleted.OldJson, StringComparison.Ordinal);
        Assert.All(trail, e => Assert.NotNull(e.Hash));

        var check = _ledger.Verify();
        Assert.True(check.Ok);
        Assert.Equal(5, check.Checked);
        Assert.Equal(_ledger.Status().HeadHash, check.HeadHash);
    }

    [Fact]
    public void The_original_transcript_cannot_be_changed()
    {
        var id = Line("kal tak bhej dunga");
        _ledger.SetEnabled(true);

        var e = Assert.Throws<SqliteException>(() => Sql($"UPDATE segments SET text = 'something else' WHERE id = {id}"));
        Assert.Contains("original transcript cannot be changed", e.Message, StringComparison.Ordinal);
        Sql($"UPDATE segments SET speaker_id = NULL WHERE id = {id}");   // naming speakers still works
        Assert.Contains("kal tak bhej dunga", _conversations.Transcript(_conversations.LatestLines(1)[0].ConversationId), StringComparison.Ordinal);
    }

    [Fact]
    public void Sealed_records_cannot_be_changed_or_deleted()
    {
        _ledger.SetEnabled(true);
        Todo("Fix it");
        _ledger.Seal();

        Assert.Throws<SqliteException>(() => Sql("UPDATE audit_log SET new_json = '{}' WHERE action = 'insert'"));
        Assert.Throws<SqliteException>(() => Sql("DELETE FROM audit_log"));
    }

    [Fact]
    public void A_rewritten_record_breaks_the_chain()
    {
        _ledger.SetEnabled(true);
        Todo("Pay the vendor 10,000");
        Todo("Send the contract");
        _ledger.Seal();

        // An attacker with the key drops the protection and rewrites history.
        Sql("DROP TRIGGER audit_sealed_bu");
        Sql("UPDATE audit_log SET new_json = replace(new_json, '10,000', '1,00,000') WHERE action = 'insert' AND new_json LIKE '%vendor%'");

        var check = _ledger.Verify();
        Assert.False(check.ChainIntact);
        Assert.Equal(_ledger.Recent().Single(e => e.NewJson?.Contains("vendor", StringComparison.Ordinal) == true).Id, check.BrokenAt);
    }

    [Fact]
    public void Changes_made_behind_the_triggers_back_are_found()
    {
        _ledger.SetEnabled(true);
        var bypassed = Todo("Approve the budget");
        var offline = Todo("Call the client");
        _ledger.Seal();

        Sql("DROP TRIGGER todo_audit_au");
        Sql($"UPDATE todos SET title = 'Approve a bigger budget' WHERE id = {bypassed.Id}");
        _ledger.SetEnabled(false);                              // recorded: turned_off
        _notes.UpdateTodo(offline.Id, new TodoChange(Title: "Call the client tomorrow"), null, byUser: true);
        _ledger.SetEnabled(true);

        var check = _ledger.Verify();
        Assert.True(check.ChainIntact);                           // the chain itself is fine...
        Assert.Equal([$"todos #{bypassed.Id}", $"todos #{offline.Id}"], check.ChangedOutside.Order());   // ...but these no longer match
        Assert.Contains(_ledger.Recent(), e => e.Action == "turned_off");
    }

    [Fact]
    public void Turning_it_off_outside_the_app_is_still_recorded()
    {
        _ledger.SetEnabled(true);
        Sql("UPDATE compliance SET enabled = 0");
        Assert.Equal("turned_off", _ledger.Recent()[0].Action);
        Assert.False(_ledger.Enabled);
    }

    [Fact]
    public void Retention_deletions_are_recorded()
    {
        _ledger.SetEnabled(true);
        Line("purani baat", 0);
        Line("aur purani baat", 10);
        Retention.Apply(_db, new PrivacySettings { KeepTranscriptDays = 30, KeepNotesDays = 0, KeepFinishedTodosDays = 0 }, T0.AddDays(60));
        Assert.Equal(2, _ledger.Recent().Count(e => e is { Table: "segments", Action: "delete" }));
        _ledger.Seal();
        Assert.True(_ledger.Verify().Ok);
    }

    [Fact]
    public void Export_has_the_summary_and_every_record()
    {
        _ledger.SetEnabled(true);
        Todo("Fix it");
        var path = _ledger.Export(Path.Combine(_dir, "exports"));

        var lines = File.ReadAllLines(path);
        Assert.Equal(3, lines.Length);                            // summary, turned_on, insert
        var summary = JsonNode.Parse(lines[0])!;
        Assert.Equal("summary", summary["kind"]!.GetValue<string>());
        Assert.True(summary["chain_intact"]!.GetValue<bool>());
        Assert.Equal(_ledger.Status().HeadHash, summary["head_hash"]!.GetValue<string>());
        Assert.Equal(64, summary["head_hash"]!.GetValue<string>().Length);
    }
}
