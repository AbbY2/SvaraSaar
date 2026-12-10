using System.Globalization;
using System.Text;
using SvaraSaar.Core.Model;
using SvaraSaar.Core.Settings;
using SvaraSaar.Data;

namespace SvaraSaar.Ai;

/// <summary>Builds the system prompt and the per-conversation input (context + transcript).</summary>
public static class ExtractionPrompt
{
    private static readonly Lazy<string> Template = new(() =>
    {
        using var stream = typeof(ExtractionPrompt).Assembly.GetManifestResourceStream("SvaraSaar.Ai.Prompts.extraction.md")
                           ?? throw new InvalidOperationException("extraction prompt resource missing");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    });

    /// <summary>Whisper language codes to the names the note-maker should expect.</summary>
    private static readonly Dictionary<string, string> LanguageNames = new()
    {
        ["hi"] = "Hindi, English and Hinglish", ["en"] = "English (with some Hindi or other Indian-language words)",
        ["mr"] = "Marathi and English", ["gu"] = "Gujarati and English", ["ta"] = "Tamil and English", ["te"] = "Telugu and English",
        ["kn"] = "Kannada and English", ["ml"] = "Malayalam and English", ["bn"] = "Bengali and English",
        ["pa"] = "Punjabi and English", ["ur"] = "Urdu and English", [""] = "English and Indian languages",
    };

    public static string System(NotesSettings settings, string? spokenLanguage = "hi", string? templateId = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var me = string.IsNullOrWhiteSpace(settings.MyName) || settings.MyName.Equals("me", StringComparison.OrdinalIgnoreCase)
            ? "the user"
            : settings.MyName.Trim();
        var template = NoteTemplates.Find(templateId ?? settings.Template);
        var templateText = template.Focus.Length == 0 ? "" : $"## This meeting: {template.Name}\n{template.Focus}\n";
        return Template.Value
            .Replace("{{LANGUAGES}}", LanguageNames.GetValueOrDefault(spokenLanguage ?? "", LanguageNames[""]), StringComparison.Ordinal)
            .Replace("{{TEMPLATE}}", templateText, StringComparison.Ordinal)
            .Replace("{{MY_NAME}}", me, StringComparison.Ordinal)
            .Replace("{{PROFILE}}", settings.Profile.Trim(), StringComparison.Ordinal)
            .Replace("{{PROJECTS}}", string.Join(", ", settings.Projects.Concat(["Personal", "Other"]).Distinct()), StringComparison.Ordinal);
    }

    /// <summary>The user message: context (date, open to-dos, recent topics) and the transcript part.</summary>
    public static string Input(Conversation conversation, string transcript, NotesStore notes, TimeZoneInfo zone, (int Part, int Of)? part = null, Meeting? meeting = null)
    {
        ArgumentNullException.ThrowIfNull(conversation);
        ArgumentNullException.ThrowIfNull(notes);
        var day = conversation.LocalDay;
        var start = TimeZoneInfo.ConvertTime(conversation.StartedAt, zone).ToString("HH:mm", CultureInfo.InvariantCulture);
        var end = TimeZoneInfo.ConvertTime(conversation.EndedAt, zone).ToString("HH:mm", CultureInfo.InvariantCulture);
        var todos = notes.ListTodos(TodoStatus.Open, limit: 25);
        var topics = notes.RecentTopics(20);
        var partText = part is { Of: > 1 } p ? $"; part {p.Part} of {p.Of} of one long conversation" : "";
        var todoText = todos.Count == 0 ? "none" : string.Join("; ", todos.Select(t => $"#{t.Id} {Short(t.Title, 70)} ({t.Owner})"));
        var topicText = topics.Count == 0 ? "none" : string.Join("; ", topics.Select(t => $"#{t.Id} {Short(t.Title, 60)} (last {t.LastDay:yyyy-MM-dd})"));
        // From the user's calendar: the meeting's title and who was invited (helps with names and the topic).
        var calendarText = meeting is null ? "" :
            $"; calendar_meeting: \"{meeting.Title}\"" + (meeting.Attendees.Count > 0 ? $" with {string.Join(", ", meeting.Attendees.Take(12))}" : "");
        return string.Create(CultureInfo.InvariantCulture,
            $"<context>date: {day:yyyy-MM-dd} ({day.DayOfWeek}); conversation: {conversation.Id} ({start}-{end}){partText}{calendarText}; " +
            $"open_todos: {todoText}; open_topics: {topicText}</context>\n<transcript>\n{transcript}\n</transcript>");
    }

    /// <summary>Rough, on-the-safe-side token count for mixed Hindi/English text (PA measured bytes/4 as too low).</summary>
    public static int EstimateTokens(string text) => (Encoding.UTF8.GetByteCount(text ?? "") / 3) + 1;

    /// <summary>Split a transcript into parts of at most <paramref name="maxTokens"/>, on line boundaries.</summary>
    public static IReadOnlyList<string> Split(string transcript, int maxTokens)
    {
        var parts = new List<string>();
        var current = new List<string>();
        var size = 0;
        foreach (var line in (transcript ?? "").Split('\n'))
        {
            var t = EstimateTokens(line);
            if (current.Count > 0 && size + t > maxTokens)
            {
                parts.Add(string.Join('\n', current));
                current.Clear();
                size = 0;
            }

            current.Add(line);
            size += t;
        }

        if (current.Count > 0)
        {
            parts.Add(string.Join('\n', current));
        }

        return parts.Count == 0 ? [""] : parts;
    }

    private static string Short(string s, int max) => s.Length <= max ? s : s[..max];
}
