using System.Globalization;
using System.Text.Json.Nodes;
using SvaraSaar.Core.Model;
using SvaraSaar.Data;

namespace SvaraSaar.App.Pages;

// Small display records for compiled bindings (x:Bind) in the page templates.

public sealed record LineItem(string Time, string Who, string Text, string Initial, Microsoft.UI.Xaml.Media.Brush Avatar, string Hint,
    Microsoft.UI.Xaml.Visibility HintVisibility, TranscriptLine Line)
{
    // One brush per colour, so an unchanged line compares equal and a live list is not rebuilt every second.
    private static readonly Dictionary<Windows.UI.Color, Microsoft.UI.Xaml.Media.SolidColorBrush> Brushes = [];

    public static Microsoft.UI.Xaml.Media.Brush BrushFor(Windows.UI.Color color)
    {
        if (!Brushes.TryGetValue(color, out var brush))
        {
            Brushes[color] = brush = new Microsoft.UI.Xaml.Media.SolidColorBrush(color);
        }

        return brush;
    }

    // Speaker badge colours: calm, readable with white text, distinct from the red/amber status colours.
    private static readonly Windows.UI.Color[] Palette =
    [
        Windows.UI.Color.FromArgb(255, 14, 116, 144), Windows.UI.Color.FromArgb(255, 21, 128, 61), Windows.UI.Color.FromArgb(255, 180, 83, 9),
        Windows.UI.Color.FromArgb(255, 190, 24, 93), Windows.UI.Color.FromArgb(255, 67, 56, 202), Windows.UI.Color.FromArgb(255, 71, 85, 105),
    ];

    private static readonly Windows.UI.Color Mine = Windows.UI.Color.FromArgb(255, 124, 58, 237);

    public static LineItem From(TranscriptLine l)
    {
        var name = l.Speaker.Length > 0 ? l.Speaker : l.Source == AudioSourceKind.Me ? "Me" : "Call";
        // Offline hints: due dates are read relative to the day the line was said.
        var hint = Core.Text.LineHints.Read(l.Text, DateOnly.FromDateTime(l.At.LocalDateTime));
        var color = l.Source == AudioSourceKind.Me && l.Speaker.Length == 0 ? Mine
            : Palette[(int)((uint)StableHash(name) % (uint)Palette.Length)];
        return new LineItem(
            l.At.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture),
            (l.Speaker.Length > 0 ? l.Speaker + " · " : "") + (l.Source == AudioSourceKind.Me ? "mic" : "call"),
            l.Text,
            char.ToUpperInvariant(name.FirstOrDefault(char.IsLetterOrDigit, '?')).ToString(),
            BrushFor(color),
            hint.IsEmpty ? "" : hint.Describe(),
            hint.IsEmpty ? Microsoft.UI.Xaml.Visibility.Collapsed : Microsoft.UI.Xaml.Visibility.Visible,
            l);
    }

    private static int StableHash(string s)
    {
        var h = 17;
        foreach (var c in s)
        {
            h = unchecked((h * 31) + c);
        }

        return h;
    }

    /// <summary>The star button: filled when the line is a key moment.</summary>
    public string StarGlyph => Line.Highlighted ? "" : "";

    public string StarLabel => Line.Highlighted ? "Remove the star" : "Star this line (a key moment)";

    // Screen readers announce list items by ToString, so every item record has a readable one.
    public override string ToString() => $"{Who}, {Time}: {Text}" + (Line.Highlighted ? " (starred)" : "");
}

/// <summary>One "ready for your calls?" issue on Today, with its fix button.</summary>
public sealed record ReadyItem(Core.ReadinessIssue Issue, string Title, string Detail, string FixLabel, Microsoft.UI.Xaml.Visibility FixVisibility)
{
    public static ReadyItem From(Core.ReadinessIssue i) => new(i, i.Title, i.Detail, i.FixLabel,
        i.Fix == Core.ReadinessFix.None ? Microsoft.UI.Xaml.Visibility.Collapsed : Microsoft.UI.Xaml.Visibility.Visible);

    public override string ToString() => $"{Title}. {Detail}";
}

public sealed record TodoItem(long Id, string Title, string Meta, string Evidence, bool Unsure)
{
    public static TodoItem From(Todo t)
    {
        var meta = new List<string> { $"T{t.Id}", t.Priority == Priorities.None ? "no priority" : t.Priority, t.Project };
        if (!t.IsMine)
        {
            meta.Add("waiting on " + t.Owner);
        }

        if (t.Due is { } due)
        {
            meta.Add(string.Create(CultureInfo.InvariantCulture, $"due {due:dd MMM}"));
        }

        if (t.RemindAt is { } remind && t.Status == TodoStatus.Open)
        {
            meta.Add("reminder " + remind.ToLocalTime().ToString("ddd d MMM HH:mm", CultureInfo.CurrentCulture));
        }

        if (t.Origin == ItemOrigin.Manual)
        {
            meta.Add("added by you");
        }

        if (t.Confidence < 0.6)
        {
            meta.Add("unsure, check");
        }

        return new TodoItem(t.Id, t.Title, string.Join(" · ", meta), string.IsNullOrWhiteSpace(t.Evidence) ? "" : $"Heard: “{t.Evidence}”", t.Confidence < 0.6);
    }

    public override string ToString() => $"{Title}. {Meta}";

    /// <summary>What screen readers say for the tick box and the edit button.</summary>
    public string DoneLabel => $"Mark done: {Title}";

    public string EditLabel => $"Edit: {Title}";
}

public sealed record ConversationItem(long Id, string Time, string Title, string Status)
{
    public static ConversationItem From(Conversation c) => new(
        c.Id,
        c.StartedAt.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture) + "–" + c.EndedAt.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture),
        c.Title ?? "(no notes yet)",
        EnumNames.ToText(c.Status).Replace('_', ' '));

    public override string ToString() => $"{Time} {Title}, {Status}";
}

public sealed record TopicItem(long Id, string Title, string Summary, string Meta)
{
    public static TopicItem From(Topic t) => new(t.Id, t.Title, t.Summary,
        string.Create(CultureInfo.InvariantCulture, $"{t.Project} · {t.FirstDay:dd MMM} – {t.LastDay:dd MMM}"));

    public override string ToString() => Title;
}

public sealed record SectionItem(string Day, string Summary, string Points)
{
    public static SectionItem From(TopicUpdate u) => new(
        u.LocalDay.ToString("dddd dd MMM yyyy", CultureInfo.InvariantCulture), u.Summary, string.Join("\n", u.Points.Select(p => "• " + p)));

    public override string ToString() => $"{Day}: {Summary}";
}

public sealed record PersonItem(long Id, string Name, string Meta, string Lines, bool IsMe)
{
    public static PersonItem From(Person p) => new(p.Id, p.Name,
        string.Create(CultureInfo.InvariantCulture, $"#{p.Id} · {(p.Kind == SpeakerKind.Me ? "you" : p.Kind == SpeakerKind.Auto ? "not named yet" : "named")} · {p.Seconds / 60:0.0} min in {p.Conversations} conversation(s)"),
        string.Join("\n", p.RecentLines.Select(l => "“" + (l.Length > 120 ? l[..120] + "…" : l) + "”")),
        p.Kind == SpeakerKind.Me);

    public override string ToString() => Name;
}

public sealed record NoteItem(string Kind, string Title, string Body, string Evidence)
{
    private static readonly Dictionary<NoteType, string> Labels = new()
    {
        [NoteType.BugExplanation] = "Bug", [NoteType.FeatureRequirement] = "Feature", [NoteType.Decision] = "Decision",
        [NoteType.Info] = "Good to know", [NoteType.Question] = "Open question",
    };

    public static NoteItem From(Note n)
    {
        var body = JsonNode.Parse(n.BodyJson)?.AsObject() ?? [];
        var lines = body.Where(kv => kv.Key != "merged_from" && kv.Value is not null)
            .Select(kv => $"{char.ToUpperInvariant(kv.Key[0])}{kv.Key[1..].Replace('_', ' ')}: " +
                          (kv.Value is JsonArray a ? string.Join("; ", a.Select(x => x?.ToString())) : kv.Value!.ToString()));
        return new NoteItem($"{Labels[n.Type]} · N{n.Id} · {n.Project}", n.Title, string.Join("\n", lines),
            string.IsNullOrWhiteSpace(n.Evidence) ? "" : $"Heard: “{n.Evidence}”" + (n.EvidenceFound ? "" : " (not found in transcript)"));
    }

    public override string ToString() => $"{Kind}: {Title}";
}

public sealed record HitItem(string Kind, string Text, string Day, string Source = "", long Id = 0)
{
    public static HitItem From(SearchHit h) => new(h.Kind switch { "segment" => "Heard", "note" => "Note", _ => "To-do" }, h.Text,
        h.LocalDay.ToString("dd MMM yyyy", CultureInfo.InvariantCulture), h.Kind, h.Id);

    public override string ToString() => $"{Kind}, {Day}: {Text}";
}
