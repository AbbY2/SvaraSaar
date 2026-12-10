using Microsoft.Data.Sqlite;
using SvaraSaar.Core.Settings;

namespace SvaraSaar.Data;

public sealed record RetentionResult(int TranscriptLines, int EmptyConversations, int Notes, int Topics, int FinishedTodos)
{
    public int Total => TranscriptLines + EmptyConversations + Notes + Topics + FinishedTodos;
}

/// <summary>
/// Retention rules: delete what is older than the user chose to keep. Transcript lines go first (the notes made
/// from them stay); notes and topics, and finished to-dos, have their own limits. Open to-dos are never deleted.
/// Logged as one "retention" event.
/// </summary>
public static class Retention
{
    public static RetentionResult Apply(SqliteConnection db, PrivacySettings rules, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(rules);
        int Run(string sql, params (string, object?)[] args)
        {
            using var cmd = Db.Command(db, sql, null, args);
            return cmd.ExecuteNonQuery();
        }

        int lines = 0, convs = 0, notes = 0, topics = 0, todos = 0;
        if (rules.KeepTranscriptDays > 0)
        {
            var cutoff = Db.Time(now.AddDays(-rules.KeepTranscriptDays));
            lines = Run("DELETE FROM segments WHERE ended_at < $c", ("$c", cutoff));
            // Conversations with no lines and no notes left are just empty shells.
            convs = Run("DELETE FROM conversations WHERE ended_at < $c AND id NOT IN (SELECT conversation_id FROM segments) " +
                        "AND id NOT IN (SELECT conversation_id FROM notes WHERE conversation_id IS NOT NULL) " +
                        "AND id NOT IN (SELECT conversation_id FROM todos WHERE conversation_id IS NOT NULL)", ("$c", cutoff));
        }

        if (rules.KeepNotesDays > 0)
        {
            var day = Db.Day(DateOnly.FromDateTime(now.LocalDateTime).AddDays(-rules.KeepNotesDays));
            notes = Run("DELETE FROM notes WHERE local_day < $d AND pinned = 0", ("$d", day));
            topics = Run("DELETE FROM topics WHERE last_day < $d AND pinned = 0 AND id NOT IN " +
                         "(SELECT topic_id FROM todos WHERE status = 'open' AND topic_id IS NOT NULL)", ("$d", day));
        }

        if (rules.KeepFinishedTodosDays > 0)
        {
            todos = Run("DELETE FROM todos WHERE status IN ('done','dropped') AND updated_at < $c",
                ("$c", Db.Time(now.AddDays(-rules.KeepFinishedTodosDays))));
        }

        var result = new RetentionResult(lines, convs, notes, topics, todos);
        if (result.Total > 0)
        {
            new EventLog(db).Log("retention",
                $"{lines} transcript lines, {convs} empty conversations, {notes} notes, {topics} topics, {todos} finished to-dos");
        }

        return result;
    }
}
