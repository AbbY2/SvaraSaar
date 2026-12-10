using System.Globalization;
using Microsoft.Data.Sqlite;
using SvaraSaar.Core;
using SvaraSaar.Core.Model;
using SvaraSaar.Data;

namespace SvaraSaar.App;

/// <summary>What you type when adding a to-do yourself.</summary>
public sealed record NewTodo(string Title, string Detail, string Owner, DateOnly? Due, string Priority, string Project, DateTimeOffset? RemindAt)
{
    /// <summary>The words heard, when the to-do was made from a transcript line.</summary>
    public string? Evidence { get; init; }

    /// <summary>The meeting the line came from.</summary>
    public long? ConversationId { get; init; }

    /// <summary>The day it belongs to (the day the line was said); today when not set.</summary>
    public DateOnly? Day { get; init; }
}

/// <summary>To-dos you add yourself, and reminders.</summary>
public sealed partial class AppHost
{
    /// <summary>
    /// Add a to-do by hand. It is yours (origin manual): re-making a meeting's notes never replaces it, and the notes
    /// can still find it again ("mentioned again") when it comes up in a call.
    /// </summary>
    public Todo AddTodoByHand(NewTodo input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var title = input.Title.Trim();
        if (title.Length == 0)
        {
            throw new ArgumentException("A to-do needs a title.", nameof(input));
        }

        var todo = Ui.Notes.AddTodo(new Todo(0, input.Day ?? DateOnly.FromDateTime(DateTime.Now), title.Length > 200 ? title[..200] : title, input.Detail.Trim(),
            TodoKind.Other, Priorities.IsValid(input.Priority) ? input.Priority : Priorities.None,
            string.IsNullOrWhiteSpace(input.Owner) ? "me" : input.Owner.Trim(), input.Due, string.IsNullOrWhiteSpace(input.Project) ? "Other" : input.Project,
            TodoStatus.Open, Evidence: string.IsNullOrWhiteSpace(input.Evidence) ? null : input.Evidence.Trim(), ConversationId: input.ConversationId,
            Origin: ItemOrigin.Manual, RemindAt: input.RemindAt));
        Events.Log("todo_added", input.ConversationId is { } c ? $"T{todo.Id} from a line of conversation {c}" : $"T{todo.Id}");
        Raise();
        WakeReminders();
        return todo;
    }

    /// <summary>
    /// Save what you changed in the edit form. Your edit is logged on the to-do and protects it: re-making the
    /// meeting's notes will not replace it.
    /// </summary>
    public Todo? EditTodo(long id, NewTodo input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var updated = Ui.Notes.UpdateTodo(id, new TodoChange(
            Title: input.Title, Detail: input.Detail, Owner: string.IsNullOrWhiteSpace(input.Owner) ? "me" : input.Owner,
            Project: input.Project, Priority: input.Priority, Due: input.Due, ClearDue: input.Due is null), null, byUser: true);
        if (updated is not null && updated.RemindAt != input.RemindAt)
        {
            Ui.Notes.SetReminder(id, input.RemindAt);
        }

        Raise();
        WakeReminders();
        return Ui.Notes.GetTodo(id);
    }

    /// <summary>Tick a to-do off (or open it again). A linked tracker item is closed or reopened too.</summary>
    public void SetTodoDone(long id, bool done)
    {
        Ui.Notes.UpdateTodo(id, new TodoChange(Status: done ? TodoStatus.Done : TodoStatus.Open), null, byUser: true);
        Raise();
        _ = Task.Run(() => SyncTodoStatusAsync(id));
    }

    /// <summary>
    /// Remove a to-do from the lists. It is marked dropped, not erased: its log keeps what happened, and the notes do
    /// not bring it back when the meeting is re-made.
    /// </summary>
    public void DropTodo(long id)
    {
        Ui.Notes.UpdateTodo(id, new TodoChange(Status: TodoStatus.Dropped), "removed by you", byUser: true);
        Ui.Notes.SetReminder(id, null);
        Events.Log("todo_dropped", $"T{id}");
        Raise();
    }

    /// <summary>Set or clear (null) when to be reminded of a to-do.</summary>
    public void SetReminder(long todoId, DateTimeOffset? at)
    {
        Ui.Notes.SetReminder(todoId, at);
        Raise();
        WakeReminders();
    }

    // ------------------------------------------------------------------ the reminder loop

    private readonly SemaphoreSlim _reminderWake = new(0, 1);

    private void WakeReminders()
    {
        if (_reminderWake.CurrentCount == 0)
        {
            try
            {
                _reminderWake.Release();
            }
            catch (SemaphoreFullException)
            {
            }
        }
    }

    /// <summary>The day the morning summary was last shown (kept in a small file so a restart does not repeat it).</summary>
    private string MorningStatePath => Path.Combine(Paths.DataDir, "morning-summary.txt");

    /// <summary>Every half minute: show reminders whose time has come, and the morning summary once a day.</summary>
    private async Task RunReminderLoopAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    ShowReminders(DateTimeOffset.Now);
                }
                catch (Exception e) when (e is SqliteException or IOException)
                {
                    AppLog.Error("to-do reminders", e);
                }

                await _reminderWake.WaitAsync(TimeSpan.FromSeconds(30), _stop.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void ShowReminders(DateTimeOffset now)
    {
        var settings = Settings.Reminders;
        if (!settings.Enabled && !settings.MorningSummary)
        {
            return;
        }

        using var db = SvaraSaarDatabase.Open(Paths.DatabasePath, DbKey);
        var notes = new NotesStore(db);
        var today = DateOnly.FromDateTime(now.LocalDateTime);
        if (settings.Enabled)
        {
            foreach (var todo in notes.DueReminders(now))
            {
                var (title, text) = TodoReminders.For(todo, today);
                Notify?.Invoke(title, text);
                notes.MarkReminded(todo.Id, now);
            }
        }

        if (settings.MorningSummary && TodoReminders.MorningDue(now.ToLocalTime(), settings.MorningAt, LastMorning()))
        {
            var (dueToday, overdue) = notes.DueBy(today);
            if (TodoReminders.Morning(dueToday, overdue) is { } summary)
            {
                Notify?.Invoke(summary.Title, summary.Text);
            }

            File.WriteAllText(MorningStatePath, today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        }
    }

    private DateOnly? LastMorning() =>
        File.Exists(MorningStatePath) && DateOnly.TryParseExact(File.ReadAllText(MorningStatePath).Trim(), "yyyy-MM-dd",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
}
