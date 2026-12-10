using System.Globalization;
using SvaraSaar.Core.Model;

namespace SvaraSaar.Core;

/// <summary>The words of to-do reminders, and when the morning summary is due. Pure, so it can be tested.</summary>
public static class TodoReminders
{
    /// <summary>The morning summary is due once a day, at or after the set time, if it was not shown today yet.</summary>
    public static bool MorningDue(DateTimeOffset localNow, TimeOnly at, DateOnly? lastShown) =>
        TimeOnly.FromDateTime(localNow.DateTime) >= at && lastShown != DateOnly.FromDateTime(localNow.DateTime);

    /// <summary>The morning summary text, or null when nothing is due or overdue (no notification then).</summary>
    public static (string Title, string Text)? Morning(IReadOnlyList<Todo> dueToday, IReadOnlyList<Todo> overdue)
    {
        ArgumentNullException.ThrowIfNull(dueToday);
        ArgumentNullException.ThrowIfNull(overdue);
        if (dueToday.Count == 0 && overdue.Count == 0)
        {
            return null;
        }

        var parts = new List<string>();
        if (dueToday.Count > 0)
        {
            parts.Add($"Due today: {List(dueToday)}");
        }

        if (overdue.Count > 0)
        {
            parts.Add($"Overdue: {List(overdue)}");
        }

        var title = (dueToday.Count, overdue.Count) switch
        {
            (> 0, > 0) => $"{dueToday.Count} due today, {overdue.Count} overdue",
            (> 0, _) => dueToday.Count == 1 ? "1 to-do due today" : $"{dueToday.Count} to-dos due today",
            _ => overdue.Count == 1 ? "1 to-do overdue" : $"{overdue.Count} to-dos overdue",
        };
        return (title, string.Join("\n", parts));

        static string List(IReadOnlyList<Todo> todos) =>
            string.Join("; ", todos.Take(3).Select(t => t.Title)) + (todos.Count > 3 ? $" and {todos.Count - 3} more" : "");
    }

    /// <summary>One to-do's reminder: its title, who it is waiting on, and when it is due.</summary>
    public static (string Title, string Text) For(Todo todo, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(todo);
        var bits = new List<string>();
        if (!todo.IsMine)
        {
            bits.Add($"waiting on {todo.Owner}");
        }

        if (todo.Due is { } due)
        {
            bits.Add(due == today ? "due today" : due < today ? $"overdue since {due.ToString("d MMM", CultureInfo.InvariantCulture)}"
                : $"due {due.ToString("ddd d MMM", CultureInfo.InvariantCulture)}");
        }

        return ("To-do reminder", todo.Title + (bits.Count > 0 ? $" ({string.Join(", ", bits)})" : ""));
    }
}
