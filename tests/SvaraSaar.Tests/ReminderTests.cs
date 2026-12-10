using Microsoft.Data.Sqlite;
using SvaraSaar.Core;
using SvaraSaar.Core.Model;
using SvaraSaar.Data;

namespace SvaraSaar.Tests;

public sealed class ReminderTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "svarasaar-reminders-" + Guid.NewGuid().ToString("N"));
    private readonly SqliteConnection _db;
    private readonly NotesStore _notes;
    private static readonly DateTimeOffset Now = new(2026, 11, 14, 10, 0, 0, TimeSpan.FromHours(5.5));

    public ReminderTests()
    {
        Directory.CreateDirectory(_dir);
        _db = SvaraSaarDatabase.Open(Path.Combine(_dir, "r.db"), "k");
        _notes = new NotesStore(_db);
    }

    public void Dispose()
    {
        _db.Dispose();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    private Todo Add(string title, DateOnly? due = null, DateTimeOffset? remind = null, string owner = "me") =>
        _notes.AddTodo(new Todo(0, DateOnly.FromDateTime(Now.DateTime), title, "", TodoKind.Other, Priorities.None, owner, due, "Work",
            TodoStatus.Open, Origin: ItemOrigin.Manual, RemindAt: remind));

    [Fact]
    public void A_manual_todo_keeps_its_reminder_and_is_reminded_once()
    {
        var key = Add("Send the payment key to Ravi", remind: Now.AddMinutes(30));
        Assert.Equal(ItemOrigin.Manual, key.Origin);
        Assert.Equal(Now.AddMinutes(30), key.RemindAt);

        Assert.Empty(_notes.DueReminders(Now));                                       // not yet
        var due = Assert.Single(_notes.DueReminders(Now.AddMinutes(30)));
        _notes.MarkReminded(due.Id, Now.AddMinutes(30));
        Assert.Empty(_notes.DueReminders(Now.AddHours(2)));                           // shown once

        _notes.SetReminder(key.Id, Now.AddDays(1));                                    // a new time: reminded again then
        Assert.Single(_notes.DueReminders(Now.AddDays(1)));
        _notes.SetReminder(key.Id, null);
        Assert.Empty(_notes.DueReminders(Now.AddDays(2)));
        Assert.Null(_notes.GetTodo(key.Id)!.RemindAt);
    }

    [Fact]
    public void Done_todos_are_not_reminded()
    {
        var t = Add("Old one", remind: Now.AddMinutes(-5));
        _notes.UpdateTodo(t.Id, new TodoChange(Status: TodoStatus.Done), null, byUser: true);
        Assert.Empty(_notes.DueReminders(Now));
    }

    [Fact]
    public void Morning_summary_lists_my_due_and_overdue_todos_once_a_day()
    {
        var today = DateOnly.FromDateTime(Now.DateTime);
        Add("Fix dashboard filter", due: today);
        Add("Clean server logs", due: today.AddDays(-2));
        Add("Waiting on Priya", due: today, owner: "Priya");                         // not mine: not in my summary
        Add("Later", due: today.AddDays(3));

        var (dueToday, overdue) = _notes.DueBy(today);
        var (title, text) = TodoReminders.Morning(dueToday, overdue)!.Value;
        Assert.Equal("1 due today, 1 overdue", title);
        Assert.Equal("Due today: Fix dashboard filter\nOverdue: Clean server logs", text);
        Assert.Null(TodoReminders.Morning([], []));                                   // nothing due: no notification

        var morning = new TimeOnly(9, 30);
        Assert.False(TodoReminders.MorningDue(Now.AddHours(-1), morning, null));      // 09:00, before the time
        Assert.True(TodoReminders.MorningDue(Now, morning, today.AddDays(-1)));
        Assert.False(TodoReminders.MorningDue(Now, morning, today));                  // already shown today
    }

    [Fact]
    public void A_reminder_says_who_it_waits_on_and_when_it_is_due()
    {
        var today = DateOnly.FromDateTime(Now.DateTime);
        var t = Add("Get the UAT sign-off", due: today.AddDays(-1), owner: "Ravi");
        Assert.Equal(("To-do reminder", "Get the UAT sign-off (waiting on Ravi, overdue since 13 Nov)"), TodoReminders.For(t, today));
        Assert.Equal(("To-do reminder", "Just this"), TodoReminders.For(Add("Just this"), today));
    }
}
