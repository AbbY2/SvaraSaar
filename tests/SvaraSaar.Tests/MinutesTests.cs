using DocumentFormat.OpenXml.Packaging;
using SvaraSaar.Ai;
using SvaraSaar.Core.Model;
using SvaraSaar.Data;

namespace SvaraSaar.Tests;

public sealed class MinutesTests
{
    private static readonly TimeZoneInfo India = TimeZoneInfo.CreateCustomTimeZone("IST", TimeSpan.FromHours(5.5), "IST", "IST");
    private static readonly DateTimeOffset Start = new(2026, 11, 12, 15, 52, 0, TimeSpan.FromHours(5.5));

    private static Minutes Sample(bool transcript = false)
    {
        var conv = new Conversation(6, new DateOnly(2026, 11, 12), Start, Start.AddMinutes(47), ConversationStatus.Processed,
            "Invoice API timeout and timezone bug fixes", "Index fix by Thursday; timezone bug by tomorrow.", "CRM", ConversationCategory.Work, "ms-teams");
        var notes = new[]
        {
            new Note(1, conv.LocalDay, NoteType.Decision, "Angular upgrade moves to next sprint",
                """{"decision":"Angular upgrade moves to next sprint","by_whom":"Abby","reason":"No room this sprint","merged_from":[3]}""", "CRM", 6),
            new Note(2, conv.LocalDay, NoteType.BugExplanation, "Invoice API timeout",
                """{"problem":"Slow query on null customer id","root_cause":"Missing index","fix":"Add an index","modules_or_files":["InvoiceService","usp_GetInvoices"],"how_to_verify":null}""", "CRM", 6),
        };
        var todos = new[]
        {
            new Todo(10, conv.LocalDay, "Send the build to QA", "", TodoKind.Deploy, "P1", "Ravi", new DateOnly(2026, 11, 19), "CRM", TodoStatus.Open),
            new Todo(11, conv.LocalDay, "Share the payment key | prod", "", TodoKind.FollowUp, Priorities.None, "me", null, "CRM", TodoStatus.Open),
            new Todo(12, conv.LocalDay, "Old item", "", TodoKind.Other, Priorities.None, "me", null, "CRM", TodoStatus.Dropped),
            new Todo(13, conv.LocalDay, "Fix the timezone filter", "", TodoKind.BugFix, "P0", "Priya", null, "CRM", TodoStatus.Done),
        };
        IReadOnlyList<TranscriptLine>? lines = transcript
            ? [new TranscriptLine(1, Start, "Ravi", AudioSourceKind.Call, "Main aaj index add kar dunga", 6),
               new TranscriptLine(2, Start.AddSeconds(20), "", AudioSourceKind.Me, "Theek hai", 6)]
            : null;
        return MeetingMinutes.Build(conv, ["Invoice API: index on customer id", "Dashboard: show IST, not UTC"], notes, todos, ["Ravi", "Priya"], lines, "Abby", India);
    }

    [Fact]
    public void Minutes_name_you_list_people_and_keep_open_actions_first()
    {
        var m = Sample();
        Assert.Equal(("Thursday, 12 November 2026", "15:52 – 16:39", "47 min", "Teams"), (m.Date, m.Time, m.Duration, m.Platform));
        Assert.Equal(["Abby", "Ravi", "Priya"], m.Attendees);
        Assert.Equal(["Send the build to QA", "Share the payment key | prod", "Fix the timezone filter"], m.Actions.Select(a => a.Task));   // dropped left out
        Assert.Equal(("Abby", "—", "—", "Open"), (m.Actions[1].Owner, m.Actions[1].Due, m.Actions[1].Priority, m.Actions[1].Status));
        Assert.Equal("Done", m.Actions[2].Status);

        var decision = Assert.Single(m.Decisions);
        Assert.Equal(["Decided by: Abby", "Reason: No room this sprint"], decision.Lines);   // the title is not repeated, merged_from hidden
        Assert.Equal(["Problem: Slow query on null customer id", "Root cause: Missing index", "Fix: Add an index",
            "Modules / files: InvoiceService; usp_GetInvoices"], Assert.Single(m.Notes).Lines);
        Assert.Empty(m.Transcript);
    }

    [Fact]
    public void Markdown_has_every_section_and_escapes_table_cells()
    {
        var md = MeetingMinutes.Markdown(Sample(transcript: true));
        Assert.StartsWith("# Minutes of meeting: Invoice API timeout and timezone bug fixes", md, StringComparison.Ordinal);
        foreach (var part in new[] { "| **Attendees** | Abby, Ravi, Priya |", "## Summary", "## Discussion", "- Dashboard: show IST, not UTC",
                     "## Decisions", "  - Decided by: Abby", "## Notes", "## Action items", "| 1 | Send the build to QA | Ravi | 19 Nov 2026 | P1 | Open |",
                     "Share the payment key \\| prod", "## Transcript", "[15:52:00] Ravi: Main aaj index add kar dunga", "[15:52:20] Abby: Theek hai",
                     "_Prepared by Abby with SvaraSaar." })
        {
            Assert.Contains(part, md, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Word_document_opens_and_has_the_action_table()
    {
        using var stream = new MemoryStream();
        MeetingMinutes.Word(Sample(transcript: true), stream);
        stream.Position = 0;
        using var doc = WordprocessingDocument.Open(stream, false);
        var text = doc.MainDocumentPart!.Document!.Body!.InnerText;
        Assert.Contains("Minutes of meeting: Invoice API timeout and timezone bug fixes", text, StringComparison.Ordinal);
        Assert.Contains("Angular upgrade moves to next sprint", text, StringComparison.Ordinal);
        Assert.Contains("Main aaj index add kar dunga", text, StringComparison.Ordinal);
        var tables = doc.MainDocumentPart.Document.Body.Elements<DocumentFormat.OpenXml.Wordprocessing.Table>().ToList();
        Assert.Equal(2, tables.Count);                                                        // details, actions
        var actionRows = tables[1].Elements<DocumentFormat.OpenXml.Wordprocessing.TableRow>().ToList();
        Assert.Equal(4, actionRows.Count);                                                    // header + 3 actions
        Assert.Equal("1Send the build to QARavi19 Nov 2026P1Open", actionRows[1].InnerText);
    }

    [Fact]
    public void A_meeting_with_nothing_yet_still_makes_minutes()
    {
        var conv = new Conversation(1, new DateOnly(2026, 11, 12), Start, Start.AddSeconds(20), ConversationStatus.Ended);
        var m = MeetingMinutes.Build(conv, [], [], [], [], null, "Me", India);
        Assert.Equal(("Meeting", "1 min", "In person / not recorded from a call app"), (m.Title, m.Duration, m.Platform));
        Assert.Equal(["Me"], m.Attendees);
        var md = MeetingMinutes.Markdown(m);
        Assert.DoesNotContain("## Action items", md, StringComparison.Ordinal);
        using var stream = new MemoryStream();
        MeetingMinutes.Word(m, stream);
        Assert.True(stream.Length > 0);
    }
}
