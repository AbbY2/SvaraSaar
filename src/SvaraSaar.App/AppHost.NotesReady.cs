using System.Globalization;
using Microsoft.Data.Sqlite;
using SvaraSaar.Core;
using SvaraSaar.Core.Model;
using SvaraSaar.Data;

namespace SvaraSaar.App;

/// <summary>"Notes ready" after a call, whichever engine made them, and the calls still waiting for notes.</summary>
public sealed partial class AppHost
{
    private static readonly TimeSpan NotesReadyEvery = TimeSpan.FromSeconds(20);

    /// <summary>Shows "notes ready" with an Open button when set by the app (conversation id, title, message); else <see cref="Notify"/>.</summary>
    public Action<long, string, string>? NotesReadyNotice { get; set; }

    private async Task RunNotesReadyLoopAsync()
    {
        using var timer = new PeriodicTimer(NotesReadyEvery);
        try
        {
            do
            {
                try
                {
                    TellNotesReady();
                }
                catch (SqliteException e)
                {
                    AppLog.Error("notes-ready check failed", e);
                }
            }
            while (await timer.WaitForNextTickAsync(_stop.Token).ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>
    /// One notification per call whose notes are now made. The events table remembers which calls were told about
    /// ("notes_ready #id"), so a restart neither repeats nor loses one; notes made while SvaraSaar was closed are told at start.
    /// </summary>
    private void TellNotesReady()
    {
        var now = DateTimeOffset.UtcNow;
        var told = Events.Recent(500, "notes_ready", now - (NotesReady.NotifyWithin * 2))
            .Select(e => long.TryParse(e.Detail?.TrimStart('#'), NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) ? id : -1)
            .ToHashSet();
        using var db = SvaraSaarDatabase.Open(Paths.DatabasePath, DbKey);
        var conversations = new ConversationStore(db, Settings.Conversations);
        var today = DateOnly.FromDateTime(DateTime.Now);
        foreach (var c in conversations.ListConversations(today.AddDays(-1), today).Where(c => NotesReady.Due(c, now, told)))
        {
            var notes = new NotesStore(db);
            var todos = notes.ListTodos(null).Where(t => t.ConversationId == c.Id && t.Status != TodoStatus.Dropped).ToList();
            var made = notes.ListNotes(c.LocalDay).Where(n => n.ConversationId == c.Id).ToList();
            var decisions = made.Count(n => n.Type == NoteType.Decision);
            var (title, message) = NotesReady.Text(c, todos.Count(t => t.IsMine), todos.Count(t => !t.IsMine), decisions, made.Count - decisions);
            Events.Log("notes_ready", $"#{c.Id}");
            if (NotesReadyNotice is { } show)
            {
                show(c.Id, title, message);
            }
            else
            {
                Notify?.Invoke(title, message);
            }
        }
    }

    /// <summary>Meetings › … › Rename: your own title for a meeting.</summary>
    public bool RenameMeeting(long conversationId, string title)
    {
        using var db = SvaraSaarDatabase.Open(Paths.DatabasePath, DbKey);
        var done = new ConversationStore(db, Settings.Conversations).Rename(conversationId, title);
        if (done)
        {
            Events.Log("meeting_renamed", $"conversation {conversationId}");
        }

        return done;
    }

    /// <summary>Meetings › … › Delete: the meeting and its transcript (and its notes and to-dos when asked).</summary>
    public bool DeleteMeeting(long conversationId, bool withNotes)
    {
        using var db = SvaraSaarDatabase.Open(Paths.DatabasePath, DbKey);
        var done = new ConversationStore(db, Settings.Conversations).Delete(conversationId, withNotes);
        if (done)
        {
            Events.Log("meeting_deleted", $"conversation {conversationId}" + (withNotes ? " with its notes and to-dos" : ""));
        }

        return done;
    }

    /// <summary>The meeting just before this one on the same day, or null.</summary>
    public Conversation? MeetingBefore(long conversationId)
    {
        using var db = SvaraSaarDatabase.Open(Paths.DatabasePath, DbKey);
        return new ConversationStore(db, Settings.Conversations).MeetingBefore(conversationId);
    }

    /// <summary>Meetings › … › Merge with the meeting before: one call again; its notes are made again.</summary>
    public bool MergeMeetings(long earlierId, long laterId)
    {
        using var db = SvaraSaarDatabase.Open(Paths.DatabasePath, DbKey);
        var done = new ConversationStore(db, Settings.Conversations).Merge(earlierId, laterId);
        if (done)
        {
            Events.Log("meetings_merged", $"conversation {laterId} into {earlierId}");
            WakeBuiltIn();      // the built-in engine re-makes the notes now; another engine does on its next run
            Raise();
        }

        return done;
    }

    /// <summary>Meetings › Split: this line and the ones after it become a new meeting; both get notes again.</summary>
    public long? SplitMeeting(long fromSegmentId)
    {
        using var db = SvaraSaarDatabase.Open(Paths.DatabasePath, DbKey);
        var newId = new ConversationStore(db, Settings.Conversations).Split(fromSegmentId);
        if (newId is { } id)
        {
            Events.Log("meeting_split", $"from line {fromSegmentId} into conversation {id}");
            WakeBuiltIn();
            Raise();
        }

        return newId;
    }

    /// <summary>"Agenda for the next meeting" from one meeting, or null.</summary>
    public string? NextAgendaFor(long conversationId)
    {
        using var db = SvaraSaarDatabase.Open(Paths.DatabasePath, DbKey);
        return Ai.Agenda.Build(new ConversationStore(db, Settings.Conversations), new NotesStore(db), conversationId, Settings.Notes.MyName,
            TimeZoneInfo.Local, DateOnly.FromDateTime(DateTime.Now));
    }

    /// <summary>"My week" on Today: Monday to today as text to paste into a weekly update.</summary>
    public string WeekText()
    {
        using var db = SvaraSaarDatabase.Open(Paths.DatabasePath, DbKey);
        return Ai.Week.Build(new ConversationStore(db, Settings.Conversations), new NotesStore(db), DateOnly.FromDateTime(DateTime.Now),
            TimeZoneInfo.Local, Settings.Notes.MyName);
    }

    /// <summary>"My stand-up" on Today: yesterday, today and blockers as text to paste.</summary>
    public string StandupText()
    {
        using var db = SvaraSaarDatabase.Open(Paths.DatabasePath, DbKey);
        return Ai.Standup.Build(new ConversationStore(db, Settings.Conversations), new NotesStore(db), Settings.Schedule,
            DateOnly.FromDateTime(DateTime.Now), TimeZoneInfo.Local);
    }

    /// <summary>The conversations with one person (heard, or named in the notes), for the Meetings "With" filter.</summary>
    public IReadOnlySet<long> ConversationIdsWith(long speakerId)
    {
        using var db = SvaraSaarDatabase.Open(Paths.DatabasePath, DbKey);
        var name = new SpeakerStore(db).Get(speakerId)?.Name ?? "";
        return new ConversationStore(db, Settings.Conversations).ConversationsWith(speakerId, name, int.MaxValue).Select(c => c.Id).ToHashSet();
    }

    /// <summary>"1:1 prep" for one voice on the People page.</summary>
    public string PersonBrief(long speakerId)
    {
        using var db = SvaraSaarDatabase.Open(Paths.DatabasePath, DbKey);
        var name = new SpeakerStore(db).Get(speakerId)?.Name ?? throw new KeyNotFoundException($"voice {speakerId} not found");
        var calls = new ConversationStore(db, Settings.Conversations).ConversationsWith(speakerId, name);
        return OneOnOneBrief.Build(name, calls, new NotesStore(db).ListTodos(TodoStatus.Open), DateOnly.FromDateTime(DateTime.Now));
    }

    /// <summary>Calls from the last two weeks still without notes, over an hour after they ended.</summary>
    public int CallsWaitingForNotes()
    {
        using var db = SvaraSaarDatabase.Open(Paths.DatabasePath, DbKey);
        var today = DateOnly.FromDateTime(DateTime.Now);
        return NotesReady.Waiting(new ConversationStore(db, Settings.Conversations).ListConversations(today.AddDays(-14), today), DateTimeOffset.UtcNow);
    }

    /// <summary>"Use built-in notes": SvaraSaar makes notes itself with its small local model (downloaded once).</summary>
    public void UseBuiltInNotes()
    {
        SaveSettings(Settings with { Notes = Settings.Notes with { Engine = Core.Settings.NotesEngine.BuiltIn } });
        Events.Log("settings_changed", "notes engine: built in (from Today)");
    }
}
