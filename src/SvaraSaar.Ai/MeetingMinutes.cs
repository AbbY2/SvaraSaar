using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using SvaraSaar.Core.Model;
using SvaraSaar.Data;

namespace SvaraSaar.Ai;

public sealed record MinutesItem(string Title, IReadOnlyList<string> Lines);

public sealed record MinutesAction(string Task, string Owner, string Due, string Priority, string Status);

/// <summary>Minutes of meeting (MoM): what to send after a call.</summary>
public sealed record Minutes(
    string Title,
    string Date,
    string Time,
    string Duration,
    string Platform,
    IReadOnlyList<string> Attendees,
    string PreparedBy,
    string Summary,
    IReadOnlyList<string> Points,
    IReadOnlyList<MinutesItem> Decisions,
    IReadOnlyList<MinutesItem> Notes,
    IReadOnlyList<MinutesAction> Actions,
    IReadOnlyList<string> Transcript)
{
    /// <summary>The lines you starred in the transcript, "10:04 Priya: …", in the order they were said.</summary>
    public IReadOnlyList<string> KeyMoments { get; init; } = [];
}

/// <summary>
/// Builds minutes of meeting from what SvaraSaar has for one conversation (summary, discussion points, notes, to-dos,
/// people, optionally the transcript) and writes them as Markdown or a Word document. "me" is written as your name,
/// since the minutes go to other people. Removed to-dos are left out.
/// </summary>
public static class MeetingMinutes
{
    private static readonly Dictionary<string, string> Labels = new(StringComparer.Ordinal)
    {
        ["problem"] = "Problem", ["root_cause"] = "Root cause", ["fix"] = "Fix", ["modules_or_files"] = "Modules / files",
        ["how_to_verify"] = "How to verify", ["what"] = "What", ["why"] = "Why", ["acceptance_criteria"] = "Acceptance criteria",
        ["screens_apis_db"] = "Screens / APIs / DB", ["decision"] = "Decision", ["by_whom"] = "Decided by", ["reason"] = "Reason",
        ["text"] = "", ["question"] = "Question", ["waiting_on"] = "Waiting on",
    };

    public static Minutes Build(Conversation conversation, IReadOnlyList<string> points, IEnumerable<Note> notes, IEnumerable<Todo> todos,
        IReadOnlyList<string> people, IReadOnlyList<TranscriptLine>? transcript, string myName, TimeZoneInfo? zone = null,
        IReadOnlyList<TranscriptLine>? highlights = null)
    {
        ArgumentNullException.ThrowIfNull(conversation);
        ArgumentNullException.ThrowIfNull(notes);
        ArgumentNullException.ThrowIfNull(todos);
        ArgumentNullException.ThrowIfNull(people);
        zone ??= TimeZoneInfo.Local;
        var me = string.IsNullOrWhiteSpace(myName) || myName == "Me" ? "Me" : myName.Trim();
        string Who(string owner) => string.Equals(owner, "me", StringComparison.OrdinalIgnoreCase) ? me : owner;

        var start = TimeZoneInfo.ConvertTime(conversation.StartedAt, zone);
        var end = TimeZoneInfo.ConvertTime(conversation.EndedAt, zone);
        var minutes = Math.Max(1, (int)Math.Round((end - start).TotalMinutes));
        var attendees = people.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).ToList();
        if (!attendees.Contains(me, StringComparer.OrdinalIgnoreCase))
        {
            attendees.Insert(0, me);
        }

        var all = notes.ToList();
        var actions = todos.Where(t => t.Status != TodoStatus.Dropped)
            .OrderBy(t => t.Status == TodoStatus.Done).ThenBy(t => Priorities.Rank(t.Priority)).ThenBy(t => t.Due ?? DateOnly.MaxValue)
            .Select(t => new MinutesAction(t.Title, Who(t.Owner), t.Due?.ToString("dd MMM yyyy", CultureInfo.InvariantCulture) ?? "—",
                t.Priority == Priorities.None ? "—" : t.Priority, t.Status == TodoStatus.Done ? "Done" : "Open"))
            .ToList();

        return new Minutes(
            conversation.Title ?? "Meeting",
            start.ToString("dddd, d MMMM yyyy", CultureInfo.InvariantCulture),
            $"{start.ToString("HH:mm", CultureInfo.InvariantCulture)} – {end.ToString("HH:mm", CultureInfo.InvariantCulture)}",
            minutes >= 60 ? $"{minutes / 60} h {minutes % 60} min" : $"{minutes} min",
            string.IsNullOrWhiteSpace(conversation.SourceApp) ? "In person / not recorded from a call app" : Core.MeetingInsights.AppName(conversation.SourceApp),
            attendees,
            me,
            conversation.Summary ?? "",
            points,
            [.. all.Where(n => n.Type == NoteType.Decision).Select(Item)],
            [.. all.Where(n => n.Type != NoteType.Decision).Select(Item)],
            actions,
            transcript?.Select(l => $"[{TimeZoneInfo.ConvertTime(l.At, zone).ToString("HH:mm:ss", CultureInfo.InvariantCulture)}] " +
                $"{(l.Speaker.Length > 0 ? l.Speaker : l.Source == AudioSourceKind.Me ? me : "Call")}: {l.Text}").ToList() ?? [])
        {
            KeyMoments = highlights?.Select(l => $"{TimeZoneInfo.ConvertTime(l.At, zone).ToString("HH:mm", CultureInfo.InvariantCulture)} " +
                $"{(l.Speaker.Length > 0 ? l.Speaker : l.Source == AudioSourceKind.Me ? me : "Call")}: {l.Text}").ToList() ?? [],
        };
    }

    private static MinutesItem Item(Note n)
    {
        var body = JsonNode.Parse(n.BodyJson)?.AsObject() ?? [];
        var lines = new List<string>();
        foreach (var (key, value) in body)
        {
            if (key == "merged_from" || value is null)
            {
                continue;
            }

            var text = value is JsonArray a ? string.Join("; ", a.Select(x => x?.ToString()).Where(x => !string.IsNullOrWhiteSpace(x))) : value.ToString();
            if (string.IsNullOrWhiteSpace(text) || (key == "decision" && text == n.Title))
            {
                continue;
            }

            var label = Labels.TryGetValue(key, out var l) ? l : char.ToUpperInvariant(key[0]) + key[1..].Replace('_', ' ');
            lines.Add(label.Length == 0 ? text : $"{label}: {text}");
        }

        return new MinutesItem(n.Title, lines);
    }

    // ------------------------------------------------------------------ Markdown

    public static string Markdown(Minutes m)
    {
        ArgumentNullException.ThrowIfNull(m);
        var sb = new StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture, $"# Minutes of meeting: {m.Title}");
        sb.AppendLine();
        sb.AppendLine("| | |");
        sb.AppendLine("|---|---|");
        foreach (var (k, v) in Info(m))
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"| **{k}** | {Cell(v)} |");
        }

        if (m.Summary.Length > 0)
        {
            sb.AppendLine().AppendLine("## Summary").AppendLine().AppendLine(m.Summary);
        }

        Bullets(sb, "Key moments", m.KeyMoments);
        Bullets(sb, "Discussion", m.Points);
        Items(sb, "Decisions", m.Decisions);
        Items(sb, "Notes", m.Notes);
        if (m.Actions.Count > 0)
        {
            sb.AppendLine().AppendLine("## Action items").AppendLine();
            sb.AppendLine("| # | Action | Owner | Due | Priority | Status |");
            sb.AppendLine("|---|---|---|---|---|---|");
            for (var i = 0; i < m.Actions.Count; i++)
            {
                var a = m.Actions[i];
                sb.AppendLine(CultureInfo.InvariantCulture, $"| {i + 1} | {Cell(a.Task)} | {Cell(a.Owner)} | {a.Due} | {a.Priority} | {a.Status} |");
            }
        }

        if (m.Transcript.Count > 0)
        {
            sb.AppendLine().AppendLine("## Transcript").AppendLine();
            foreach (var line in m.Transcript)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"{line}  ");
            }
        }

        sb.AppendLine().AppendLine(CultureInfo.InvariantCulture, $"_Prepared by {m.PreparedBy} with SvaraSaar. Please reply with any corrections._");
        return sb.ToString();

        static string Cell(string s) => s.Replace("|", "\\|", StringComparison.Ordinal).Replace('\n', ' ');
    }

    private static IEnumerable<(string, string)> Info(Minutes m) =>
    [
        ("Date", m.Date), ("Time", $"{m.Time} ({m.Duration})"), ("Platform", m.Platform),
        ("Attendees", string.Join(", ", m.Attendees)), ("Prepared by", m.PreparedBy),
    ];

    private static void Bullets(StringBuilder sb, string heading, IReadOnlyList<string> items)
    {
        if (items.Count == 0)
        {
            return;
        }

        sb.AppendLine().AppendLine(CultureInfo.InvariantCulture, $"## {heading}").AppendLine();
        foreach (var item in items)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"- {item}");
        }
    }

    private static void Items(StringBuilder sb, string heading, IReadOnlyList<MinutesItem> items)
    {
        if (items.Count == 0)
        {
            return;
        }

        sb.AppendLine().AppendLine(CultureInfo.InvariantCulture, $"## {heading}").AppendLine();
        foreach (var item in items)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"- **{item.Title}**");
            foreach (var line in item.Lines)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"  - {line}");
            }
        }
    }

    // ------------------------------------------------------------------ Word

    /// <summary>Write the minutes as a Word document (.docx) to <paramref name="output"/>.</summary>
    public static void Word(Minutes m, Stream output)
    {
        ArgumentNullException.ThrowIfNull(m);
        using var doc = WordprocessingDocument.Create(output, WordprocessingDocumentType.Document);
        var main = doc.AddMainDocumentPart();
        var body = new Body();
        main.Document = new Document(body);

        body.Append(Para($"Minutes of meeting: {m.Title}", size: 32, bold: true, after: 120));
        body.Append(Table(["", ""], Info(m).Select(r => new[] { r.Item1, r.Item2 }).ToList(), firstColumnBold: true, header: false));

        if (m.Summary.Length > 0)
        {
            body.Append(Heading("Summary"));
            body.Append(Para(m.Summary));
        }

        foreach (var (heading, lines) in new[] { ("Key moments", m.KeyMoments), ("Discussion", m.Points) })
        {
            if (lines.Count == 0)
            {
                continue;
            }

            body.Append(Heading(heading));
            foreach (var p in lines)
            {
                body.Append(Para("•  " + p, indent: 240));
            }
        }

        foreach (var (heading, items) in new[] { ("Decisions", m.Decisions), ("Notes", m.Notes) })
        {
            if (items.Count == 0)
            {
                continue;
            }

            body.Append(Heading(heading));
            foreach (var item in items)
            {
                body.Append(Para("•  " + item.Title, bold: true, indent: 240, after: 40));
                foreach (var line in item.Lines)
                {
                    body.Append(Para(line, indent: 600, after: 40, size: 20));
                }
            }
        }

        if (m.Actions.Count > 0)
        {
            body.Append(Heading("Action items"));
            body.Append(Table(["#", "Action", "Owner", "Due", "Priority", "Status"],
                [.. m.Actions.Select((a, i) => new[] { (i + 1).ToString(CultureInfo.InvariantCulture), a.Task, a.Owner, a.Due, a.Priority, a.Status })],
                firstColumnBold: false, header: true));
        }

        if (m.Transcript.Count > 0)
        {
            body.Append(Heading("Transcript"));
            foreach (var line in m.Transcript)
            {
                body.Append(Para(line, size: 18, after: 20));
            }
        }

        body.Append(Para($"Prepared by {m.PreparedBy} with SvaraSaar. Please reply with any corrections.", size: 18, italic: true, before: 240));
        body.Append(new SectionProperties(new PageMargin { Top = 1080, Bottom = 1080, Left = 1080U, Right = 1080U }));
        main.Document.Save();
    }

    private static Paragraph Heading(string text) => Para(text, size: 26, bold: true, before: 240, after: 80, color: "4B2E83");

    private static Paragraph Para(string text, int size = 22, bool bold = false, bool italic = false, int before = 0, int after = 80,
        int indent = 0, string? color = null)
    {
        var props = new RunProperties(new RunFonts { Ascii = "Calibri", HighAnsi = "Calibri", ComplexScript = "Nirmala UI" },
            new FontSize { Val = size.ToString(CultureInfo.InvariantCulture) });
        if (bold)
        {
            props.Append(new Bold());
        }

        if (italic)
        {
            props.Append(new Italic());
        }

        if (color is not null)
        {
            props.Append(new Color { Val = color });
        }

        var pp = new ParagraphProperties(new SpacingBetweenLines
        {
            Before = before.ToString(CultureInfo.InvariantCulture),
            After = after.ToString(CultureInfo.InvariantCulture),
        });
        if (indent > 0)
        {
            pp.Append(new Indentation { Left = indent.ToString(CultureInfo.InvariantCulture) });
        }

        return new Paragraph(pp, new Run(props, new Text(text) { Space = SpaceProcessingModeValues.Preserve }));
    }

    private static Table Table(string[] headers, IReadOnlyList<string[]> rows, bool firstColumnBold, bool header)
    {
        static BorderType Line<T>() where T : BorderType, new() => new T { Val = BorderValues.Single, Size = 4, Color = "BFBFBF" };
        var table = new Table(new TableProperties(
            new TableWidth { Type = TableWidthUnitValues.Pct, Width = "5000" },
            new TableBorders(Line<TopBorder>(), Line<BottomBorder>(), Line<LeftBorder>(), Line<RightBorder>(),
                Line<InsideHorizontalBorder>(), Line<InsideVerticalBorder>())));
        if (header)
        {
            table.Append(Row(headers, bold: true, shade: "EDE7F6"));
        }

        foreach (var r in rows)
        {
            table.Append(Row(r, bold: false, shade: null, firstBold: firstColumnBold));
        }

        return table;

        static TableRow Row(string[] cells, bool bold, string? shade, bool firstBold = false)
        {
            var row = new TableRow();
            for (var i = 0; i < cells.Length; i++)
            {
                var cellProps = new TableCellProperties();
                if (shade is not null)
                {
                    cellProps.Append(new Shading { Val = ShadingPatternValues.Clear, Fill = shade, Color = "auto" });
                }

                row.Append(new TableCell(cellProps, Para(cells[i], size: 20, bold: bold || (firstBold && i == 0), after: 0)));
            }

            return row;
        }
    }
}
