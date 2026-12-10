namespace SvaraSaar.Data;

/// <summary>
/// Database migrations. Each entry upgrades from version (index) to version (index + 1) and only ever
/// adds things. Times are UTC ISO 8601 text ("yyyy-MM-ddTHH:mm:ss.fffZ", sortable); local_day is the
/// user's calendar day, for display only.
/// </summary>
internal static class Schema
{
    // FTS5 tokenizer: the extra M* categories keep Devanagari vowel signs inside words.
    private const string Tokenizer = "tokenize=\"unicode61 remove_diacritics 2 categories 'L* N* Co M*'\"";

    public static readonly string[] Migrations =
    [
        // v1: PA's v3 model plus the SvaraSaar changes from the blueprint (UTC times, source app,
        // edited_by_user, external task id).
        $"""
        CREATE TABLE conversations (
          id INTEGER PRIMARY KEY,
          local_day TEXT NOT NULL,
          started_at TEXT NOT NULL,
          ended_at TEXT NOT NULL,
          title TEXT,
          summary TEXT,
          people TEXT NOT NULL DEFAULT '[]',
          points TEXT NOT NULL DEFAULT '[]',
          project TEXT,
          category TEXT CHECK (category IN ('work','personal','small_talk')),
          source_app TEXT,
          status TEXT NOT NULL DEFAULT 'open'
            CHECK (status IN ('open','ended','processing','processed','skipped','error')),
          error TEXT,
          processed_at TEXT
        );
        CREATE INDEX conv_time ON conversations(ended_at);
        CREATE INDEX conv_day ON conversations(local_day, started_at);

        CREATE TABLE speakers (
          id INTEGER PRIMARY KEY,
          name TEXT NOT NULL,
          kind TEXT NOT NULL DEFAULT 'auto' CHECK (kind IN ('me','named','auto')),
          centroid BLOB,
          samples INTEGER NOT NULL DEFAULT 0,
          seconds REAL NOT NULL DEFAULT 0,
          merged_into INTEGER REFERENCES speakers(id),
          created_at TEXT NOT NULL,
          last_heard TEXT
        );

        CREATE TABLE segments (
          id INTEGER PRIMARY KEY,
          conversation_id INTEGER NOT NULL REFERENCES conversations(id) ON DELETE CASCADE,
          local_day TEXT NOT NULL,
          started_at TEXT NOT NULL,
          ended_at TEXT NOT NULL,
          source TEXT NOT NULL CHECK (source IN ('me','call')),
          source_app TEXT,
          text TEXT NOT NULL,
          lang TEXT,
          avg_logprob REAL,
          speaker_id INTEGER REFERENCES speakers(id),
          speaker_score REAL,
          hint TEXT
        );
        CREATE INDEX seg_conv ON segments(conversation_id, started_at);
        CREATE INDEX seg_time ON segments(source, started_at);
        CREATE INDEX seg_speaker ON segments(speaker_id);

        CREATE TABLE topics (
          id INTEGER PRIMARY KEY,
          title TEXT NOT NULL,
          project TEXT NOT NULL DEFAULT 'Other',
          status TEXT NOT NULL DEFAULT 'active' CHECK (status IN ('active','closed')),
          summary TEXT NOT NULL DEFAULT '',
          first_day TEXT NOT NULL,
          last_day TEXT NOT NULL,
          pinned INTEGER NOT NULL DEFAULT 0,
          created_at TEXT NOT NULL,
          updated_at TEXT NOT NULL
        );
        CREATE INDEX topic_last ON topics(status, last_day);

        CREATE TABLE topic_updates (
          id INTEGER PRIMARY KEY,
          topic_id INTEGER NOT NULL REFERENCES topics(id) ON DELETE CASCADE,
          local_day TEXT NOT NULL,
          conversation_id INTEGER REFERENCES conversations(id) ON DELETE SET NULL,
          summary TEXT NOT NULL DEFAULT '',
          points TEXT NOT NULL DEFAULT '[]',
          people TEXT NOT NULL DEFAULT '[]',
          created_at TEXT NOT NULL
        );
        CREATE INDEX tu_topic ON topic_updates(topic_id, local_day);

        CREATE TABLE notes (
          id INTEGER PRIMARY KEY,
          local_day TEXT NOT NULL,
          conversation_id INTEGER REFERENCES conversations(id) ON DELETE SET NULL,
          topic_id INTEGER REFERENCES topics(id) ON DELETE SET NULL,
          type TEXT NOT NULL
            CHECK (type IN ('bug_explanation','feature_requirement','decision','info','question')),
          project TEXT NOT NULL DEFAULT 'Other',
          title TEXT NOT NULL,
          body TEXT NOT NULL DEFAULT '{"{}"}',
          evidence TEXT,
          evidence_found INTEGER NOT NULL DEFAULT 0,
          pinned INTEGER NOT NULL DEFAULT 0,
          origin TEXT NOT NULL DEFAULT 'ai' CHECK (origin IN ('ai','assistant','manual')),
          edited_by_user INTEGER NOT NULL DEFAULT 0,
          created_at TEXT NOT NULL,
          updated_at TEXT NOT NULL
        );
        CREATE INDEX note_day ON notes(local_day, type);

        CREATE TABLE todos (
          id INTEGER PRIMARY KEY,
          local_day TEXT NOT NULL,
          conversation_id INTEGER REFERENCES conversations(id) ON DELETE SET NULL,
          topic_id INTEGER REFERENCES topics(id) ON DELETE SET NULL,
          title TEXT NOT NULL,
          detail TEXT NOT NULL DEFAULT '',
          kind TEXT NOT NULL DEFAULT 'other',
          priority TEXT NOT NULL DEFAULT 'none',
          owner TEXT NOT NULL DEFAULT 'me',
          due TEXT,
          project TEXT NOT NULL DEFAULT 'Other',
          status TEXT NOT NULL DEFAULT 'open' CHECK (status IN ('open','done','dropped')),
          stage TEXT NOT NULL DEFAULT 'todo' CHECK (stage IN ('todo','doing','blocked')),
          confidence REAL NOT NULL DEFAULT 1.0,
          evidence TEXT,
          origin TEXT NOT NULL DEFAULT 'ai' CHECK (origin IN ('ai','assistant','manual')),
          edited_by_user INTEGER NOT NULL DEFAULT 0,
          external_id TEXT,
          log TEXT NOT NULL DEFAULT '[]',
          created_at TEXT NOT NULL,
          updated_at TEXT NOT NULL,
          done_at TEXT
        );
        CREATE INDEX todo_status ON todos(status, priority);

        CREATE TABLE events (
          id INTEGER PRIMARY KEY,
          at TEXT NOT NULL,
          kind TEXT NOT NULL,
          detail TEXT
        );

        CREATE TABLE processing_runs (
          id INTEGER PRIMARY KEY,
          conversation_id INTEGER,
          started_at TEXT NOT NULL,
          finished_at TEXT,
          engine TEXT,
          model TEXT,
          input_tokens INTEGER,
          output_tokens INTEGER,
          status TEXT NOT NULL,
          error TEXT
        );

        CREATE VIRTUAL TABLE segments_fts USING fts5(text, content='segments', content_rowid='id', {Tokenizer});
        CREATE VIRTUAL TABLE notes_fts USING fts5(title, body, content='notes', content_rowid='id', {Tokenizer});
        CREATE VIRTUAL TABLE todos_fts USING fts5(title, detail, content='todos', content_rowid='id', {Tokenizer});

        CREATE TRIGGER seg_ai AFTER INSERT ON segments BEGIN
          INSERT INTO segments_fts(rowid, text) VALUES (new.id, new.text); END;
        CREATE TRIGGER seg_ad AFTER DELETE ON segments BEGIN
          INSERT INTO segments_fts(segments_fts, rowid, text) VALUES ('delete', old.id, old.text); END;
        CREATE TRIGGER seg_au AFTER UPDATE OF text ON segments BEGIN
          INSERT INTO segments_fts(segments_fts, rowid, text) VALUES ('delete', old.id, old.text);
          INSERT INTO segments_fts(rowid, text) VALUES (new.id, new.text); END;

        CREATE TRIGGER note_ai AFTER INSERT ON notes BEGIN
          INSERT INTO notes_fts(rowid, title, body) VALUES (new.id, new.title, new.body); END;
        CREATE TRIGGER note_ad AFTER DELETE ON notes BEGIN
          INSERT INTO notes_fts(notes_fts, rowid, title, body) VALUES ('delete', old.id, old.title, old.body); END;
        CREATE TRIGGER note_au AFTER UPDATE OF title, body ON notes BEGIN
          INSERT INTO notes_fts(notes_fts, rowid, title, body) VALUES ('delete', old.id, old.title, old.body);
          INSERT INTO notes_fts(rowid, title, body) VALUES (new.id, new.title, new.body); END;

        CREATE TRIGGER todo_ai AFTER INSERT ON todos BEGIN
          INSERT INTO todos_fts(rowid, title, detail) VALUES (new.id, new.title, new.detail); END;
        CREATE TRIGGER todo_ad AFTER DELETE ON todos BEGIN
          INSERT INTO todos_fts(todos_fts, rowid, title, detail) VALUES ('delete', old.id, old.title, old.detail); END;
        CREATE TRIGGER todo_au AFTER UPDATE OF title, detail ON todos BEGIN
          INSERT INTO todos_fts(todos_fts, rowid, title, detail) VALUES ('delete', old.id, old.title, old.detail);
          INSERT INTO todos_fts(rowid, title, detail) VALUES (new.id, new.title, new.detail); END;
        """,

        // v2: meetings from the user's calendar (ICS feed), for meeting titles, attendees and pre-meeting briefs.
        """
        CREATE TABLE calendar_events (
          id INTEGER PRIMARY KEY,
          uid TEXT NOT NULL,
          starts_at TEXT NOT NULL,
          ends_at TEXT NOT NULL,
          title TEXT NOT NULL,
          attendees TEXT NOT NULL DEFAULT '[]',
          organizer TEXT,
          location TEXT
        );
        CREATE INDEX cal_time ON calendar_events(starts_at);
        """,

        // v3: the usage meter: speech minutes and model tokens per engine per day.
        """
        CREATE TABLE usage (
          local_day TEXT NOT NULL,
          kind TEXT NOT NULL CHECK (kind IN ('speech','model')),
          engine TEXT NOT NULL,
          requests INTEGER NOT NULL DEFAULT 0,
          audio_seconds REAL NOT NULL DEFAULT 0,
          input_tokens INTEGER NOT NULL DEFAULT 0,
          output_tokens INTEGER NOT NULL DEFAULT 0,
          PRIMARY KEY (local_day, kind, engine)
        );
        """,

        // v4: compliance mode: an audit row for every change (written by triggers, so the app, the MCP server and
        // retention are all covered), a locked original transcript, and a hash chain sealed by the app.
        Compliance(),

        // v5: team workspace: this PC's membership (the team key itself is in the DPAPI-sealed secret store),
        // the topics it shares, and what teammates shared (decrypted copies, read-only).
        """
        CREATE TABLE team_state (
          id INTEGER PRIMARY KEY CHECK (id = 1),
          team_id TEXT NOT NULL,
          name TEXT NOT NULL,
          folder TEXT NOT NULL,
          member_id TEXT NOT NULL,
          member_name TEXT NOT NULL,
          role TEXT NOT NULL CHECK (role IN ('admin','member')),
          admin_public_key TEXT NOT NULL,
          policy_json TEXT,
          joined_at TEXT NOT NULL,
          last_sync TEXT,
          last_error TEXT
        );
        CREATE TABLE shared_topics (
          topic_id INTEGER PRIMARY KEY,
          item_id TEXT NOT NULL UNIQUE,
          shared_at TEXT NOT NULL,
          published_hash TEXT,
          unshared INTEGER NOT NULL DEFAULT 0
        );
        CREATE TABLE team_items (
          item_id TEXT PRIMARY KEY,
          author_id TEXT NOT NULL,
          author_name TEXT NOT NULL,
          title TEXT NOT NULL,
          project TEXT NOT NULL,
          summary TEXT NOT NULL,
          content_json TEXT NOT NULL,
          updated_at TEXT NOT NULL,
          deleted INTEGER NOT NULL DEFAULT 0
        );
        CREATE TABLE team_members (
          member_id TEXT PRIMARY KEY,
          name TEXT NOT NULL,
          role TEXT NOT NULL,
          joined_at TEXT NOT NULL
        );
        """,

        // v6: meaning search. One vector per piece (a few consecutive transcript lines, a note, a to-do). Only ids
        // are kept, never a copy of the text, so retention and "delete" still remove what was said.
        """
        CREATE TABLE meaning_index (
          id INTEGER PRIMARY KEY,
          kind TEXT NOT NULL CHECK (kind IN ('heard','note','todo')),
          ref_id INTEGER NOT NULL,
          last_ref_id INTEGER NOT NULL,
          conversation_id INTEGER,
          local_day TEXT NOT NULL,
          model TEXT NOT NULL,
          content_hash TEXT NOT NULL,
          vector BLOB NOT NULL,
          UNIQUE (kind, ref_id)
        );
        CREATE INDEX meaning_day ON meaning_index(local_day);
        CREATE INDEX meaning_conv ON meaning_index(conversation_id);
        """,

        // v7: to-do reminders. remind_at = when to remind (UTC); reminded_at = when the reminder was shown, so it shows once.
        """
        ALTER TABLE todos ADD COLUMN remind_at TEXT;
        ALTER TABLE todos ADD COLUMN reminded_at TEXT;
        CREATE INDEX todo_remind ON todos(remind_at) WHERE remind_at IS NOT NULL;
        """,

        // v8: highlighted transcript lines ("key moments"). A line removed by retention takes its highlight with it.
        """
        CREATE TABLE highlights (
          segment_id INTEGER PRIMARY KEY REFERENCES segments(id) ON DELETE CASCADE,
          created_at TEXT NOT NULL
        );
        """,
    ];

    /// <summary>The columns each audited table records (before and after every change).</summary>
    // A property, not a field: Migrations (initialised above) already needs it.
    internal static (string Table, string Short, string[] Columns)[] Audited =>
    [
        ("segments", "seg", ["conversation_id", "started_at", "ended_at", "source", "text", "speaker_id"]),
        ("notes", "note", ["conversation_id", "topic_id", "type", "project", "title", "body", "evidence", "pinned", "origin", "edited_by_user"]),
        ("todos", "todo", ["conversation_id", "topic_id", "title", "detail", "kind", "priority", "owner", "due", "project", "status", "stage", "evidence", "origin", "edited_by_user", "external_id"]),
        ("topic_updates", "tu", ["topic_id", "local_day", "conversation_id", "summary", "points", "people"]),
    ];

    /// <summary>json_object(...) of a row's audited columns, as the triggers write it (prefix "NEW." or "OLD.", or "" for the row itself).</summary>
    internal static string RowJson(string table, string prefix) =>
        "json_object(" + string.Join(", ", Audited.Single(a => a.Table == table).Columns.Select(c => $"'{c}', {prefix}{c}")) + ")";

    private static string Compliance()
    {
        const string On = "(SELECT enabled FROM compliance WHERE id = 1) = 1";
        const string Now = "strftime('%Y-%m-%dT%H:%M:%fZ', 'now')";
        var sb = new System.Text.StringBuilder();
        sb.AppendLine(System.Globalization.CultureInfo.InvariantCulture, $"""
            CREATE TABLE compliance (id INTEGER PRIMARY KEY CHECK (id = 1), enabled INTEGER NOT NULL DEFAULT 0, changed_at TEXT);
            INSERT INTO compliance(id, enabled) VALUES (1, 0);
            CREATE TABLE audit_log (
              id INTEGER PRIMARY KEY,
              at TEXT NOT NULL,
              table_name TEXT NOT NULL,
              row_id INTEGER,
              action TEXT NOT NULL,
              old_json TEXT,
              new_json TEXT,
              prev_hash TEXT,
              hash TEXT
            );
            CREATE INDEX audit_row ON audit_log(table_name, row_id);
            -- Turning compliance mode on or off is always recorded, even when done outside the app.
            CREATE TRIGGER compliance_au AFTER UPDATE ON compliance BEGIN
              INSERT INTO audit_log(at, table_name, row_id, action, old_json, new_json)
              VALUES ({Now}, 'compliance', 1, CASE NEW.enabled WHEN 1 THEN 'turned_on' ELSE 'turned_off' END,
                      json_object('enabled', OLD.enabled), json_object('enabled', NEW.enabled)); END;
            -- Sealed audit rows cannot be changed or removed.
            CREATE TRIGGER audit_sealed_bu BEFORE UPDATE ON audit_log WHEN OLD.hash IS NOT NULL BEGIN
              SELECT RAISE(ABORT, 'compliance mode: sealed audit records cannot be changed'); END;
            CREATE TRIGGER audit_bd BEFORE DELETE ON audit_log BEGIN
              SELECT RAISE(ABORT, 'compliance mode: audit records cannot be deleted'); END;
            -- The original transcript cannot be rewritten while compliance mode is on.
            CREATE TRIGGER seg_locked BEFORE UPDATE OF text, started_at, ended_at, source ON segments WHEN {On} BEGIN
              SELECT RAISE(ABORT, 'compliance mode: the original transcript cannot be changed'); END;
            """);
        foreach (var (table, s, _) in Audited)
        {
            sb.AppendLine(System.Globalization.CultureInfo.InvariantCulture, $"""
                CREATE TRIGGER {s}_audit_ai AFTER INSERT ON {table} WHEN {On} BEGIN
                  INSERT INTO audit_log(at, table_name, row_id, action, new_json) VALUES ({Now}, '{table}', NEW.id, 'insert', {RowJson(table, "NEW.")}); END;
                CREATE TRIGGER {s}_audit_au AFTER UPDATE ON {table} WHEN {On} AND {RowJson(table, "OLD.")} IS NOT {RowJson(table, "NEW.")} BEGIN
                  INSERT INTO audit_log(at, table_name, row_id, action, old_json, new_json) VALUES ({Now}, '{table}', NEW.id, 'update', {RowJson(table, "OLD.")}, {RowJson(table, "NEW.")}); END;
                CREATE TRIGGER {s}_audit_ad AFTER DELETE ON {table} WHEN {On} BEGIN
                  INSERT INTO audit_log(at, table_name, row_id, action, old_json) VALUES ({Now}, '{table}', OLD.id, 'delete', {RowJson(table, "OLD.")}); END;
                """);
        }

        return sb.ToString();
    }

    public static int LatestVersion => Migrations.Length;
}
