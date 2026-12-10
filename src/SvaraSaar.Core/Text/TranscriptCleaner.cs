using System.Text.RegularExpressions;

namespace SvaraSaar.Core.Text;

/// <summary>Removes text Whisper invents during silence or music, and collapses repeat loops.</summary>
public static partial class TranscriptCleaner
{
    /// <summary>Clean one line; returns "" when the whole line is junk.</summary>
    public static string Clean(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "";
        }

        var t = Spaces().Replace(text, " ").Trim();
        t = RepeatLoop().Replace(t, "$1");   // "ok ok ok ok" -> "ok"
        return Junk().IsMatch(t) ? "" : t;
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    // A phrase of 2-40 characters repeated three or more times in a row.
    [GeneratedRegex(@"\b(.{2,40}?)(?:[\s,.]+\1\b){2,}", RegexOptions.IgnoreCase)]
    private static partial Regex RepeatLoop();

    [GeneratedRegex(
        @"^(thank(s| you)( so much)?( for watching| for listening)?[.!]?|subtitles? by.*|" +
        @"(please )?(like and )?subscribe.*|you|bye[.!]?|\.+|music|\[.*\]|\(.*\))$",
        RegexOptions.IgnoreCase)]
    private static partial Regex Junk();
}
