using System.Globalization;
using SvaraSaar.Core.Model;

namespace SvaraSaar.Core;

/// <summary>
/// "Draft a follow-up" for a to-do you are waiting on someone for: a short, polite message naming the task, the call
/// it came from and how late it is, to edit and paste into Teams, Slack or WhatsApp. No model; nothing is sent.
/// </summary>
public static class FollowUpDraft
{
    public static string Build(Todo todo, Conversation? call, string myName, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(todo);
        var who = todo.Owner.Trim();
        var first = who.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? who;
        var task = $"“{todo.Title.Trim().TrimEnd('.', '!', '?')}”";        // titles are commands: quoted, they read as a name
        var from = call is { } c
            ? $" from our call on {c.LocalDay.ToString("ddd d MMM", CultureInfo.InvariantCulture)}" +
              (string.IsNullOrWhiteSpace(c.Title) ? "" : $" ({c.Title.Trim()})")
            : todo.LocalDay < today ? $" (we spoke about it on {todo.LocalDay.ToString("ddd d MMM", CultureInfo.InvariantCulture)})" : "";
        var when = todo.Due switch
        {
            { } d when d < today => $" It was due {d.ToString("ddd d MMM", CultureInfo.InvariantCulture)}, so could you share where it stands?",
            { } d when d == today => " It is due today; is it on track?",
            { } d => $" It is due {d.ToString("ddd d MMM", CultureInfo.InvariantCulture)}; is it on track?",
            _ => " Is there any update?",
        };
        var me = string.IsNullOrWhiteSpace(myName) || myName.Equals("me", StringComparison.OrdinalIgnoreCase) ? "" : $"\n\nThanks,\n{myName.Trim()}";
        return $"Hi {first}, a quick check on {task}{from}.{when}{(me.Length == 0 ? " Thanks!" : me)}";
    }
}
