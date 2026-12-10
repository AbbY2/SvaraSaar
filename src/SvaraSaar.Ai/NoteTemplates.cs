namespace SvaraSaar.Ai;

/// <summary>A kind of meeting and what its notes should focus on (added to the note-maker's instructions).</summary>
public sealed record NoteTemplate(string Id, string Name, string Focus);

/// <summary>
/// Note templates. The output shape never changes (topics, notes, to-dos), so every template works with the
/// same importer, board and hand-off; a template only tells the note-maker what matters in that kind of meeting.
/// </summary>
public static class NoteTemplates
{
    public static IReadOnlyList<NoteTemplate> All { get; } =
    [
        new("general", "General work meeting", ""),
        new("standup", "Daily standup",
            "This is a daily standup. Make one topic per person, titled \"<Name>: standup\", with points for what they did, " +
            "what they will do next and what blocks them. Every blocker is a to-do owned by whoever must remove it. Skip small talk."),
        new("client", "Client requirements",
            "This is a requirements call with a client. Every feature, change or rule the client asks for is a feature_requirement " +
            "note with clear acceptance criteria and the screens, APIs or data it touches. Open questions to the client are question " +
            "notes with waiting_on set. Commitments made to the client (dates, deliveries) are to-dos with due dates."),
        new("sales", "Sales call",
            "This is a sales call. Capture the customer's needs and pain points, budget, timeline, decision makers and objections as " +
            "topic points. Next steps promised by either side are to-dos with owners and dates. Pricing or terms agreed are decisions."),
        new("interview", "Interview",
            "This is a job interview. Make topics for each area discussed (experience, skills, problem solving, culture). Points record " +
            "what the candidate said, factually; do not judge or score the candidate. Follow-ups for the interviewer are to-dos."),
        new("one-on-one", "One-on-one",
            "This is a one-on-one. Topics are the subjects raised (work, goals, feedback, support needed). Agreements are decisions; " +
            "actions either person promised are to-dos. Keep personal matters out unless they are work arrangements."),
    ];

    public static NoteTemplate Find(string? id) =>
        All.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase)) ?? All[0];
}
