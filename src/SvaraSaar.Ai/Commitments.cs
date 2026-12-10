using System.Globalization;
using System.Text;
using SvaraSaar.Core.Model;
using SvaraSaar.Core.Settings;
using SvaraSaar.Data;

namespace SvaraSaar.Ai;

public enum CommitmentState
{
    Overdue,
    DueSoon,
    Stale,
    OnTrack,
    Kept,
}

/// <summary>One promise: a to-do with who it is owed to or by, where it was made and how it stands.</summary>
public sealed record Commitment(Todo Todo, string Counterparty, DateOnly MadeOn, string? Meeting, CommitmentState State, int AgeDays)
{
    public bool ByMe => Todo.IsMine;

    /// <summary>"overdue 2 days", "due tomorrow", "no date for 16 days", "due Fri 13 Nov".</summary>
    public string StateText(DateOnly today) => State switch
    {
        CommitmentState.Kept => "kept",
        CommitmentState.Overdue => $"overdue {Days(today.DayNumber - Todo.Due!.Value.DayNumber)}",
        CommitmentState.DueSoon when Todo.Due == today => "due today",
        CommitmentState.DueSoon when Todo.Due == today.AddDays(1) => "due tomorrow",
        CommitmentState.Stale => $"no date for {Days(AgeDays)}",
        _ when Todo.Due is { } d => "due " + d.ToString("ddd d MMM", CultureInfo.InvariantCulture),
        _ => $"no date, {Days(AgeDays)} old",
    };

    private static string Days(int n) => n == 1 ? "1 day" : $"{n} days";
}

public sealed record CommitmentsView(
    DateOnly Today,
    DateOnly WeekStart,
    IReadOnlyList<Commitment> MadeByMe,
    IReadOnlyList<Commitment> MadeToMe,
    IReadOnlyList<Commitment> KeptThisWeek,
    int NewThisWeek)
{
    public int Overdue => MadeByMe.Count(c => c.State == CommitmentState.Overdue);

    public int OwedOverdue => MadeToMe.Count(c => c.State == CommitmentState.Overdue);
}

/// <summary>
/// The commitments tracker (v2): promises you made and promises made to you, from the to-dos the notes found
/// (each with the words it came from). Overdue, due soon and going stale come first. The weekly digest is a
/// Markdown page for the past week: what you kept, what is new, what is overdue and whom to chase.
/// </summary>
public sealed class CommitmentTracker(ConversationStore conversations, NotesStore notes, CommitmentSettings settings, string myName, TimeZoneInfo? zone = null)
{
    private readonly TimeZoneInfo _zone = zone ?? TimeZoneInfo.Local;

    public static DateOnly WeekStart(DateOnly day) => day.AddDays(-(((int)day.DayOfWeek + 6) % 7));

    /// <summary>Open promises now, and what was kept and made from <paramref name="weekStart"/> (this week's Monday by default) to today.</summary>
    public CommitmentsView Build(DateOnly today, DateOnly? weekStart = null)
    {
        var start = weekStart ?? WeekStart(today);
        var end = weekStart is null ? today : start.AddDays(6);
        var meetings = new Dictionary<long, (string? Title, IReadOnlyList<string> People)>();
        (string? Title, IReadOnlyList<string> People) Meeting(long? id)
        {
            if (id is not { } c)
            {
                return (null, []);
            }

            if (!meetings.TryGetValue(c, out var m))
            {
                m = (conversations.GetConversation(c)?.Title, notes.PeopleIn(c));
                meetings[c] = m;
            }

            return m;
        }

        Commitment Make(Todo t, CommitmentState? forced = null)
        {
            var (title, people) = Meeting(t.ConversationId);
            var counterparty = t.IsMine ? string.Join(", ", people.Where(p => !IsMe(p)).Take(2)) : t.Owner;
            var age = today.DayNumber - t.LocalDay.DayNumber;
            return new Commitment(t, counterparty, t.LocalDay, title, forced ?? State(t, today, age), age);
        }

        var open = notes.ListTodos(TodoStatus.Open).Select(t => Make(t)).OrderBy(c => c.State).ThenBy(c => c.Todo.Due ?? DateOnly.MaxValue)
            .ThenBy(c => Priorities.Rank(c.Todo.Priority)).ToList();
        var kept = Enumerable.Range(0, end.DayNumber - start.DayNumber + 1)
            .SelectMany(d => notes.TodosDoneOn(start.AddDays(d), _zone)).Select(t => Make(t, CommitmentState.Kept)).ToList();
        var made = notes.ListTodos(null).Count(t => t.LocalDay >= start && t.LocalDay <= end);
        return new CommitmentsView(today, start, [.. open.Where(c => c.ByMe)], [.. open.Where(c => !c.ByMe)], kept, made);
    }

    /// <summary>The weekly digest as Markdown, for the week starting <paramref name="weekStart"/> (what is open is as of today).</summary>
    public string Digest(DateOnly today, DateOnly weekStart)
    {
        var v = Build(today, weekStart);
        var sb = new StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture, $"# Your commitments: week of {weekStart:d MMM yyyy}");
        sb.AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture,
            $"**Kept:** {v.KeptThisWeek.Count} · **New:** {v.NewThisWeek} · **You owe:** {v.MadeByMe.Count} ({v.Overdue} overdue) · **Owed to you:** {v.MadeToMe.Count} ({v.OwedOverdue} overdue)");
        Section(sb, "Promises you made", v.MadeByMe, today, "Nothing open. Well done.");
        Section(sb, "Promised to you (chase these)", v.MadeToMe, today, "Nobody owes you anything right now.");
        Section(sb, "Kept this week", v.KeptThisWeek, today, "Nothing marked done this week.");
        return sb.ToString().TrimEnd();
    }

    private static void Section(StringBuilder sb, string title, IReadOnlyList<Commitment> items, DateOnly today, string empty)
    {
        sb.AppendLine().Append("## ").AppendLine(title);
        if (items.Count == 0)
        {
            sb.AppendLine(empty);
            return;
        }

        foreach (var c in items)
        {
            var t = c.Todo;
            sb.Append("- ").Append(c.State == CommitmentState.Kept ? "✓ " : "").Append(t.Priority == Priorities.None ? "" : $"[{t.Priority}] ").Append(t.Title);
            var meta = new List<string>();
            if (c.Counterparty.Length > 0)
            {
                meta.Add((c.ByMe ? "to " : "by ") + c.Counterparty);
            }

            meta.Add(c.State is CommitmentState.Overdue or CommitmentState.Stale ? $"**{c.StateText(today)}**" : c.StateText(today));
            meta.Add(t.ConversationId is null
                ? string.Create(CultureInfo.InvariantCulture, $"added on {c.MadeOn:d MMM}")
                : string.Create(CultureInfo.InvariantCulture, $"from {(c.Meeting is null ? "a meeting" : $"\"{c.Meeting}\"")} on {c.MadeOn:d MMM}"));
            meta.Add($"T{t.Id}");
            sb.Append(" (").Append(string.Join(" · ", meta)).AppendLine(")");
            if (!string.IsNullOrWhiteSpace(t.Evidence) && c.State != CommitmentState.Kept)
            {
                sb.Append("  > ").AppendLine(t.Evidence);
            }
        }
    }

    private CommitmentState State(Todo t, DateOnly today, int age) => t.Due switch
    {
        { } d when d < today => CommitmentState.Overdue,
        { } d when d <= today.AddDays(2) => CommitmentState.DueSoon,
        null when age >= settings.StaleAfterDays => CommitmentState.Stale,
        _ => CommitmentState.OnTrack,
    };

    private bool IsMe(string person) =>
        person.Equals("me", StringComparison.OrdinalIgnoreCase) ||
        (myName.Length > 0 && person.Split(' ')[0].Equals(myName.Split(' ')[0], StringComparison.OrdinalIgnoreCase));
}
