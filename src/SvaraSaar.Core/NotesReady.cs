using SvaraSaar.Core.Model;

namespace SvaraSaar.Core;

/// <summary>
/// "Notes ready" after a call: one notification per conversation once its notes are made (by any engine: built-in,
/// an endpoint, or Claude Code over MCP), saying what came out of it, with Open. And the count of calls still waiting
/// for notes, for Today's readiness check. Before this, a call's notes appeared silently, or (with Claude Code as the
/// engine, the default) not until the user ran the skill, and nothing said so.
/// </summary>
public static class NotesReady
{
    /// <summary>Only recent calls get a notification (not old ones processed in bulk).</summary>
    public static readonly TimeSpan NotifyWithin = TimeSpan.FromHours(24);

    /// <summary>A call counts as waiting for notes once it has been over this long.</summary>
    public static readonly TimeSpan WaitingAfter = TimeSpan.FromHours(1);

    /// <summary>Processed, recent, real talk (not small talk), and not told about yet.</summary>
    public static bool Due(Conversation c, DateTimeOffset now, IReadOnlySet<long> alreadyTold)
    {
        ArgumentNullException.ThrowIfNull(c);
        ArgumentNullException.ThrowIfNull(alreadyTold);
        return c.Status == ConversationStatus.Processed && c.Category != ConversationCategory.SmallTalk &&
               now - c.EndedAt <= NotifyWithin && !alreadyTold.Contains(c.Id);
    }

    /// <summary>Calls over an hour old, from the last two weeks, still without notes (not failed or skipped).</summary>
    public static int Waiting(IEnumerable<Conversation> conversations, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(conversations);
        return conversations.Count(c => c.Status is ConversationStatus.Open or ConversationStatus.Ended &&
                                        now - c.EndedAt > WaitingAfter && now - c.EndedAt <= TimeSpan.FromDays(14));
    }

    /// <summary>"Notes ready: Invoice API sync" / "3 to-dos (1 yours), 2 decisions, 1 note. Priya to send ...".</summary>
    public static (string Title, string Message) Text(Conversation c, int myTodos, int theirTodos, int decisions, int otherNotes)
    {
        ArgumentNullException.ThrowIfNull(c);
        var parts = new List<string>();
        var todos = myTodos + theirTodos;
        if (todos > 0)
        {
            parts.Add($"{todos} to-do{(todos == 1 ? "" : "s")}" + (myTodos == todos ? (todos == 1 ? " (yours)" : " (all yours)") : myTodos > 0 ? $" ({myTodos} yours)" : " (others')"));
        }

        if (decisions > 0)
        {
            parts.Add($"{decisions} decision{(decisions == 1 ? "" : "s")}");
        }

        if (otherNotes > 0)
        {
            parts.Add($"{otherNotes} note{(otherNotes == 1 ? "" : "s")}");
        }

        var what = parts.Count == 0 ? "No to-dos or decisions in this one." : string.Join(", ", parts) + ".";
        var summary = (c.Summary ?? "").Trim();
        if (summary.Length > 140)
        {
            summary = summary[..139].TrimEnd() + "…";
        }

        return ($"Notes ready: {(string.IsNullOrWhiteSpace(c.Title) ? "your call" : c.Title.Trim())}", summary.Length > 0 ? $"{what} {summary}" : what);
    }
}
