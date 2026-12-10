using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using SvaraSaar.Core.Model;

namespace SvaraSaar.Data;

/// <summary>A change to a to-do. Null fields stay as they are.</summary>
public sealed record TodoChange(
    TodoStatus? Status = null,
    TodoStage? Stage = null,
    string? Priority = null,
    DateOnly? Due = null,
    string? Title = null,
    long? TopicId = null,
    string? Detail = null,
    string? Owner = null,
    string? Project = null,
    bool ClearDue = false);

public sealed record TodoLogEntry(DateTimeOffset At, string Text);

public sealed record TopicDetail(Topic Topic, IReadOnlyList<TopicUpdate> Updates, IReadOnlyList<Note> Notes, IReadOnlyList<Todo> Todos);

/// <summary>
/// Topics (with dated sections that are never edited), notes and to-dos. Items the user (or an
/// assistant acting for them) changed get <c>edited_by_user = 1</c>, so re-processing a conversation never
/// replaces their work. Automatic updates such as "mentioned again" leave that flag alone (PA's
/// updated_at test could not tell the two apart).
/// </summary>
public sealed class NotesStore(SqliteConnection db)
{
    private const string TodoColumns =
        "id, local_day, title, detail, kind, priority, owner, due, project, status, stage, confidence, evidence, " +
        "conversation_id, topic_id, origin, edited_by_user, external_id, remind_at";

    private const string NoteColumns =
        "id, local_day, type, title, body, project, conversation_id, topic_id, evidence, evidence_found, pinned, origin, edited_by_user";

    // ------------------------------------------------------------------ topics
    public IReadOnlyList<Topic> RecentTopics(int limit) =>
        ReadTopics("SELECT * FROM topics WHERE status = 'active' ORDER BY last_day DESC, updated_at DESC LIMIT $n", ("$n", limit));

    public Topic? GetTopic(long id) => ReadTopics("SELECT * FROM topics WHERE id = $id", ("$id", id)) is [var t, ..] ? t : null;

    public Topic? FindTopic(string title, string project) =>
        ReadTopics("SELECT * FROM topics WHERE lower(title) = lower($t) AND project = $p", ("$t", title), ("$p", project)) is [var t, ..] ? t : null;

    public IReadOnlyList<Topic> TopicsTouchedOn(DateOnly day) =>
        ReadTopics("SELECT DISTINCT t.* FROM topics t JOIN topic_updates u ON u.topic_id = t.id WHERE u.local_day = $d " +
                   "ORDER BY t.updated_at DESC", ("$d", Db.Day(day)));

    public long CreateTopic(string title, string project, DateOnly day)
    {
        var now = Db.Time(DateTimeOffset.UtcNow);
        using var cmd = Db.Command(db,
            "INSERT INTO topics(title, project, first_day, last_day, created_at, updated_at) VALUES ($t, $p, $d, $d, $now, $now) RETURNING id",
            null, ("$t", title), ("$p", project), ("$d", Db.Day(day)), ("$now", now));
        return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    /// <summary>Append today's section to a topic and make its summary the latest state.</summary>
    public void AddTopicUpdate(long topicId, DateOnly day, long? conversationId, string summary, IReadOnlyList<string> points, IReadOnlyList<string> people)
    {
        using var tx = db.BeginTransaction();
        var now = Db.Time(DateTimeOffset.UtcNow);
        using (var add = Db.Command(db,
            "INSERT INTO topic_updates(topic_id, local_day, conversation_id, summary, points, people, created_at) VALUES ($t, $d, $c, $s, $p, $pe, $now)",
            tx, ("$t", topicId), ("$d", Db.Day(day)), ("$c", conversationId), ("$s", summary), ("$p", Db.Json(points)), ("$pe", Db.Json(people)), ("$now", now)))
        {
            add.ExecuteNonQuery();
        }

        using (var upd = Db.Command(db,
            "UPDATE topics SET summary = CASE WHEN $s = '' THEN summary ELSE $s END, last_day = max(last_day, $d), updated_at = $now WHERE id = $t",
            tx, ("$s", summary), ("$d", Db.Day(day)), ("$now", now), ("$t", topicId)))
        {
            upd.ExecuteNonQuery();
        }

        tx.Commit();
    }

    public void DeleteTopicUpdatesFor(long conversationId)
    {
        using var cmd = Db.Command(db, "DELETE FROM topic_updates WHERE conversation_id = $c", null, ("$c", conversationId));
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// The same subject became two topics: move every dated section, note and to-do of <paramref name="sourceId"/>
    /// to <paramref name="targetId"/> (nothing is lost), widen its day range and delete the source card.
    /// </summary>
    public Topic MergeTopics(long sourceId, long targetId)
    {
        if (sourceId == targetId)
        {
            throw new ArgumentException("Cannot merge a topic into itself.", nameof(targetId));
        }

        _ = GetTopic(sourceId) ?? throw new KeyNotFoundException($"topic {sourceId} not found");
        _ = GetTopic(targetId) ?? throw new KeyNotFoundException($"topic {targetId} not found");
        using var tx = db.BeginTransaction();
        foreach (var table in new[] { "topic_updates", "notes", "todos" })
        {
            using var move = Db.Command(db, $"UPDATE {table} SET topic_id = $t WHERE topic_id = $s", tx, ("$t", targetId), ("$s", sourceId));
            move.ExecuteNonQuery();
        }

        using (var range = Db.Command(db,
            "UPDATE topics SET first_day = coalesce((SELECT min(local_day) FROM topic_updates WHERE topic_id = $t), first_day), " +
            "last_day = coalesce((SELECT max(local_day) FROM topic_updates WHERE topic_id = $t), last_day), " +
            "summary = coalesce((SELECT summary FROM topic_updates WHERE topic_id = $t AND summary <> '' ORDER BY local_day DESC, id DESC LIMIT 1), summary), " +
            "updated_at = $now WHERE id = $t", tx, ("$t", targetId), ("$now", Db.Time(DateTimeOffset.UtcNow))))
        {
            range.ExecuteNonQuery();
        }

        using (var delete = Db.Command(db, "DELETE FROM topics WHERE id = $s", tx, ("$s", sourceId)))
        {
            delete.ExecuteNonQuery();
        }

        tx.Commit();
        return GetTopic(targetId)!;
    }

    public TopicDetail? GetTopicDetail(long id)
    {
        if (GetTopic(id) is not { } topic)
        {
            return null;
        }

        var updates = new List<TopicUpdate>();
        using (var cmd = Db.Command(db,
            "SELECT id, topic_id, local_day, conversation_id, summary, points, people FROM topic_updates WHERE topic_id = $t ORDER BY local_day, id",
            null, ("$t", id)))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
            {
                updates.Add(new TopicUpdate(r.GetInt64(0), r.GetInt64(1), Db.ReadDay(r.GetString(2)), r.IsDBNull(3) ? null : r.GetInt64(3),
                    r.GetString(4), Db.JsonList(r.GetString(5)), Db.JsonList(r.GetString(6))));
            }
        }

        return new TopicDetail(topic, updates,
            ReadNotes($"SELECT {NoteColumns} FROM notes WHERE topic_id = $t ORDER BY id", ("$t", id)),
            ReadTodos($"SELECT {TodoColumns} FROM todos WHERE topic_id = $t ORDER BY id", ("$t", id)));
    }

    // ------------------------------------------------------------------ notes
    public long AddNote(Note note)
    {
        ArgumentNullException.ThrowIfNull(note);
        var now = Db.Time(DateTimeOffset.UtcNow);
        using var cmd = Db.Command(db,
            "INSERT INTO notes(local_day, conversation_id, topic_id, type, project, title, body, evidence, evidence_found, origin, created_at, updated_at) " +
            "VALUES ($d, $c, $t, $type, $p, $title, $body, $e, $ef, $o, $now, $now) RETURNING id", null,
            ("$d", Db.Day(note.LocalDay)), ("$c", note.ConversationId), ("$t", note.TopicId), ("$type", Db.EnumText(note.Type)),
            ("$p", note.Project), ("$title", note.Title), ("$body", note.BodyJson), ("$e", note.Evidence),
            ("$ef", note.EvidenceFound ? 1 : 0), ("$o", Db.EnumText(note.Origin)), ("$now", now));
        return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    /// <summary>Automatic update (merging the next part of a long call); does not count as a user edit.</summary>
    public void UpdateNoteBody(long id, string bodyJson, long? topicId)
    {
        using var cmd = Db.Command(db,
            "UPDATE notes SET body = $b, topic_id = coalesce(topic_id, $t), updated_at = $now WHERE id = $id", null,
            ("$b", bodyJson), ("$t", topicId), ("$now", Db.Time(DateTimeOffset.UtcNow)), ("$id", id));
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<Note> ListNotes(DateOnly? day = null, NoteType? type = null) =>
        ReadNotes($"SELECT {NoteColumns} FROM notes WHERE ($d IS NULL OR local_day = $d) AND ($t IS NULL OR type = $t) ORDER BY id",
            ("$d", day is { } d ? Db.Day(d) : null), ("$t", type is { } t ? Db.EnumText(t) : null));

    /// <summary>
    /// Remove notes made from this conversation (by a model or an assistant) that nobody edited, before
    /// re-processing it. Only manual notes and edited ones are kept.
    /// </summary>
    public int DeleteAutoNotesFor(long conversationId)
    {
        using var cmd = Db.Command(db,
            "DELETE FROM notes WHERE conversation_id = $c AND origin <> 'manual' AND edited_by_user = 0", null, ("$c", conversationId));
        return cmd.ExecuteNonQuery();
    }

    // ------------------------------------------------------------------ to-dos
    public Todo AddTodo(Todo todo)
    {
        ArgumentNullException.ThrowIfNull(todo);
        var now = Db.Time(DateTimeOffset.UtcNow);
        using var cmd = Db.Command(db,
            "INSERT INTO todos(local_day, conversation_id, topic_id, title, detail, kind, priority, owner, due, project, status, stage, " +
            "confidence, evidence, origin, remind_at, created_at, updated_at) VALUES ($d, $c, $t, $title, $detail, $k, $pr, $o, $due, $p, $s, $st, " +
            "$conf, $e, $origin, $remind, $now, $now) RETURNING id", null,
            ("$d", Db.Day(todo.LocalDay)), ("$c", todo.ConversationId), ("$t", todo.TopicId), ("$title", todo.Title), ("$detail", todo.Detail),
            ("$k", Db.EnumText(todo.Kind)), ("$pr", todo.Priority), ("$o", todo.Owner), ("$due", todo.Due is { } due ? Db.Day(due) : null),
            ("$p", todo.Project), ("$s", Db.EnumText(todo.Status)), ("$st", Db.EnumText(todo.Stage)), ("$conf", Math.Clamp(todo.Confidence, 0, 1)),
            ("$e", todo.Evidence), ("$origin", Db.EnumText(todo.Origin)), ("$remind", todo.RemindAt is { } r ? Db.Time(r) : null), ("$now", now));
        var id = Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        return GetTodo(id)!;
    }

    public Todo? GetTodo(long id) => ReadTodos($"SELECT {TodoColumns} FROM todos WHERE id = $id", ("$id", id)) is [var t, ..] ? t : null;

    /// <summary>Set (or clear, with null) when to be reminded of a to-do. A new time is reminded again even if an old one was.</summary>
    public bool SetReminder(long id, DateTimeOffset? at)
    {
        using var cmd = Db.Command(db, "UPDATE todos SET remind_at = $r, reminded_at = NULL WHERE id = $id", null,
            ("$r", at is { } a ? Db.Time(a) : null), ("$id", id));
        return cmd.ExecuteNonQuery() == 1;
    }

    /// <summary>Open to-dos whose reminder time has come and that were not reminded yet, oldest reminder first.</summary>
    public IReadOnlyList<Todo> DueReminders(DateTimeOffset now) =>
        ReadTodos($"SELECT {TodoColumns} FROM todos WHERE status = 'open' AND remind_at IS NOT NULL AND remind_at <= $now " +
                  "AND reminded_at IS NULL ORDER BY remind_at, id", ("$now", Db.Time(now)));

    /// <summary>The reminder was shown: it does not show again (until a new time is set).</summary>
    public void MarkReminded(long id, DateTimeOffset at)
    {
        using var cmd = Db.Command(db, "UPDATE todos SET reminded_at = $a WHERE id = $id", null, ("$a", Db.Time(at)), ("$id", id));
        cmd.ExecuteNonQuery();
    }

    /// <summary>My open to-dos due on or before <paramref name="day"/>: the morning summary.</summary>
    public (IReadOnlyList<Todo> DueToday, IReadOnlyList<Todo> Overdue) DueBy(DateOnly day)
    {
        var mine = ListTodos(TodoStatus.Open).Where(t => t.IsMine && t.Due is not null).ToList();
        return ([.. mine.Where(t => t.Due == day)], [.. mine.Where(t => t.Due < day)]);
    }

    /// <summary>To-dos by status (null = all), most urgent first, then by due date.</summary>
    public IReadOnlyList<Todo> ListTodos(TodoStatus? status = TodoStatus.Open, int limit = 500)
    {
        var rows = ReadTodos($"SELECT {TodoColumns} FROM todos WHERE ($s IS NULL OR status = $s) ORDER BY id LIMIT $n",
            ("$s", status is { } s ? Db.EnumText(s) : null), ("$n", limit));
        return [.. rows.OrderBy(t => Priorities.Rank(t.Priority)).ThenBy(t => t.Due ?? DateOnly.MaxValue).ThenBy(t => t.Id)];
    }

    /// <summary>The people named in a conversation's topic sections (who was there), in order of first mention.</summary>
    public IReadOnlyList<string> PeopleIn(long conversationId)
    {
        using var cmd = Db.Command(db, "SELECT people FROM topic_updates WHERE conversation_id = $c ORDER BY id", null, ("$c", conversationId));
        using var r = cmd.ExecuteReader();
        var people = new List<string>();
        while (r.Read())
        {
            foreach (var p in Db.JsonList(r.GetString(0)))
            {
                if (!people.Contains(p, StringComparer.OrdinalIgnoreCase))
                {
                    people.Add(p);
                }
            }
        }

        return people;
    }

    public IReadOnlyList<Todo> TodosDoneOn(DateOnly day, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        var midnight = day.ToDateTime(TimeOnly.MinValue);
        var start = new DateTimeOffset(midnight, zone.GetUtcOffset(midnight));
        return ReadTodos($"SELECT {TodoColumns} FROM todos WHERE status = 'done' AND done_at >= $a AND done_at < $b ORDER BY done_at",
            ("$a", Db.Time(start)), ("$b", Db.Time(start.AddDays(1))));
    }

    /// <summary>
    /// Change a to-do and log what happened. <paramref name="byUser"/> = the user or their assistant made the
    /// change (protects it from re-processing); false = an automatic update such as "mentioned again".
    /// </summary>
    public Todo? UpdateTodo(long id, TodoChange change, string? comment, bool byUser)
    {
        ArgumentNullException.ThrowIfNull(change);
        var current = GetTodo(id);
        if (current is null)
        {
            return null;
        }

        var log = ReadLog(id);
        var now = DateTimeOffset.UtcNow;
        if (change.Status is { } s && s != current.Status)
        {
            log.Add(new TodoLogEntry(now, $"status {Db.EnumText(current.Status)} -> {Db.EnumText(s)}"));
        }

        if (change.Stage is { } st && st != current.Stage)
        {
            log.Add(new TodoLogEntry(now, $"moved to {Db.EnumText(st)}"));
        }

        var priority = change.Priority is { } p && Priorities.IsValid(p) ? p : current.Priority;
        var status = change.Status ?? current.Status;
        var title = change.Title is { } t && t.Trim().Length > 0 ? t.Trim() : current.Title;
        var detail = change.Detail?.Trim() ?? current.Detail;
        var owner = change.Owner is { } o && o.Trim().Length > 0 ? o.Trim() : current.Owner;
        var project = change.Project is { } pr && pr.Trim().Length > 0 ? pr.Trim() : current.Project;
        var newDue = change.ClearDue ? null : change.Due ?? current.Due;

        // Say which fields a person changed, so the log shows how the to-do came to read as it does.
        var edited = new List<string>();
        if (title != current.Title)
        {
            edited.Add($"title (was \"{current.Title}\")");
        }

        if (detail != current.Detail)
        {
            edited.Add("details");
        }

        if (!string.Equals(owner, current.Owner, StringComparison.Ordinal))
        {
            edited.Add($"owner {current.Owner} -> {owner}");
        }

        if (project != current.Project)
        {
            edited.Add($"project {current.Project} -> {project}");
        }

        if (priority != current.Priority)
        {
            edited.Add($"priority {current.Priority} -> {priority}");
        }

        if (newDue != current.Due)
        {
            edited.Add(newDue is { } nd ? $"due {nd.ToString("dd MMM", CultureInfo.InvariantCulture)}" : "no due date");
        }

        if (edited.Count > 0 && byUser)
        {
            log.Add(new TodoLogEntry(now, "edited: " + string.Join(", ", edited)));
        }

        if (!string.IsNullOrWhiteSpace(comment))
        {
            log.Add(new TodoLogEntry(now, comment.Trim()));
        }

        using var cmd = Db.Command(db,
            "UPDATE todos SET status = $s, stage = $st, priority = $p, due = $due, title = $title, detail = $detail, owner = $owner, " +
            "project = $project, topic_id = $topic, log = $log, updated_at = $now, edited_by_user = max(edited_by_user, $by), " +
            "done_at = CASE WHEN $s = 'done' THEN coalesce(done_at, $now) ELSE NULL END WHERE id = $id", null,
            ("$s", Db.EnumText(status)), ("$st", Db.EnumText(change.Stage ?? current.Stage)), ("$p", priority),
            ("$due", newDue is { } due ? Db.Day(due) : null), ("$title", title), ("$detail", detail), ("$owner", owner), ("$project", project),
            ("$topic", change.TopicId ?? current.TopicId), ("$log", JsonSerializer.Serialize(log)),
            ("$now", Db.Time(now)), ("$by", byUser ? 1 : 0), ("$id", id));
        cmd.ExecuteNonQuery();
        return GetTodo(id);
    }

    /// <summary>Link a to-do to the item it became in a tracker ("github:42"), and log it.</summary>
    public void SetExternalId(long todoId, string externalId, string trackerName)
    {
        var log = ReadLog(todoId);
        log.Add(new TodoLogEntry(DateTimeOffset.UtcNow, $"sent to {trackerName} as {externalId}"));
        using var cmd = Db.Command(db, "UPDATE todos SET external_id = $e, log = $l WHERE id = $id", null,
            ("$e", externalId), ("$l", JsonSerializer.Serialize(log)), ("$id", todoId));
        cmd.ExecuteNonQuery();
    }

    public List<TodoLogEntry> ReadLog(long todoId)
    {
        using var cmd = Db.Command(db, "SELECT log FROM todos WHERE id = $id", null, ("$id", todoId));
        return cmd.ExecuteScalar() is string json ? JsonSerializer.Deserialize<List<TodoLogEntry>>(json) ?? [] : [];
    }

    /// <summary>Remove open to-dos made from this conversation that nobody edited, before re-processing it.</summary>
    public int DeleteAutoTodosFor(long conversationId)
    {
        using var cmd = Db.Command(db,
            "DELETE FROM todos WHERE conversation_id = $c AND origin <> 'manual' AND edited_by_user = 0 AND status = 'open'", null, ("$c", conversationId));
        return cmd.ExecuteNonQuery();
    }

    // ------------------------------------------------------------------ AI runs
    public long StartRun(long conversationId, string engine, string model)
    {
        using var cmd = Db.Command(db,
            "INSERT INTO processing_runs(conversation_id, started_at, engine, model, status) VALUES ($c, $now, $e, $m, 'running') RETURNING id",
            null, ("$c", conversationId), ("$now", Db.Time(DateTimeOffset.UtcNow)), ("$e", engine), ("$m", model));
        return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    public void FinishRun(long runId, string status, long? inputTokens = null, long? outputTokens = null, string? error = null)
    {
        using var cmd = Db.Command(db,
            "UPDATE processing_runs SET finished_at = $now, status = $s, input_tokens = $i, output_tokens = $o, error = $e WHERE id = $id",
            null, ("$now", Db.Time(DateTimeOffset.UtcNow)), ("$s", status), ("$i", inputTokens), ("$o", outputTokens), ("$e", error), ("$id", runId));
        cmd.ExecuteNonQuery();
    }

    // ------------------------------------------------------------------ readers
    private List<Topic> ReadTopics(string sql, params (string, object?)[] args)
    {
        using var cmd = Db.Command(db, sql, null, args);
        using var r = cmd.ExecuteReader();
        var list = new List<Topic>();
        while (r.Read())
        {
            list.Add(new Topic(r.GetInt64(r.GetOrdinal("id")), r.GetString(r.GetOrdinal("title")), r.GetString(r.GetOrdinal("project")),
                r.GetString(r.GetOrdinal("summary")), Db.ReadDay(r.GetString(r.GetOrdinal("first_day"))), Db.ReadDay(r.GetString(r.GetOrdinal("last_day"))),
                r.GetString(r.GetOrdinal("status")) == "closed", r.GetInt64(r.GetOrdinal("pinned")) != 0));
        }

        return list;
    }

    private List<Note> ReadNotes(string sql, params (string, object?)[] args)
    {
        using var cmd = Db.Command(db, sql, null, args);
        using var r = cmd.ExecuteReader();
        var list = new List<Note>();
        while (r.Read())
        {
            list.Add(new Note(r.GetInt64(0), Db.ReadDay(r.GetString(1)), Db.ParseEnum<NoteType>(r.GetString(2)) ?? NoteType.Info, r.GetString(3),
                r.GetString(4), r.GetString(5), r.IsDBNull(6) ? null : r.GetInt64(6), r.IsDBNull(7) ? null : r.GetInt64(7),
                r.IsDBNull(8) ? null : r.GetString(8), r.GetInt64(9) != 0, r.GetInt64(10) != 0,
                Db.ParseEnum<ItemOrigin>(r.GetString(11)) ?? ItemOrigin.Ai, r.GetInt64(12) != 0));
        }

        return list;
    }

    private List<Todo> ReadTodos(string sql, params (string, object?)[] args)
    {
        using var cmd = Db.Command(db, sql, null, args);
        using var r = cmd.ExecuteReader();
        var list = new List<Todo>();
        while (r.Read())
        {
            list.Add(new Todo(r.GetInt64(0), Db.ReadDay(r.GetString(1)), r.GetString(2), r.GetString(3),
                Db.ParseEnum<TodoKind>(r.GetString(4)) ?? TodoKind.Other, r.GetString(5), r.GetString(6),
                r.IsDBNull(7) ? null : Db.ReadDay(r.GetString(7)), r.GetString(8),
                Db.ParseEnum<TodoStatus>(r.GetString(9)) ?? TodoStatus.Open, Db.ParseEnum<TodoStage>(r.GetString(10)) ?? TodoStage.Todo,
                r.GetDouble(11), r.IsDBNull(12) ? null : r.GetString(12), r.IsDBNull(13) ? null : r.GetInt64(13),
                r.IsDBNull(14) ? null : r.GetInt64(14), Db.ParseEnum<ItemOrigin>(r.GetString(15)) ?? ItemOrigin.Ai,
                r.GetInt64(16) != 0, r.IsDBNull(17) ? null : r.GetString(17), r.IsDBNull(18) ? null : Db.ReadTime(r.GetString(18))));
        }

        return list;
    }
}
