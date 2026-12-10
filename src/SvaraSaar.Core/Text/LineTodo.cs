using System.Text.RegularExpressions;
using SvaraSaar.Core.Model;

namespace SvaraSaar.Core.Text;

/// <summary>A to-do drafted from one transcript line, for the user to check in the form before it is added.</summary>
public sealed record LineTodoDraft(string Title, string Owner, DateOnly? Due, string Priority, string Evidence);

/// <summary>
/// "Add as a to-do" on a transcript line: the line becomes the title, and the offline <see cref="LineHints"/> fill in
/// priority, due date and owner. "I'll do it" means the speaker: on the user's mic that is the user ("me"), on the
/// call side it is that voice. A line that opens with a name ("Priya, send the update") is addressed to that person.
/// The words heard are kept as the to-do's evidence. Only a draft: the user edits it before adding.
/// </summary>
public static partial class LineTodo
{
    private const int MaxTitle = 200;
    private const int MaxEvidence = 300;

    public static LineTodoDraft Draft(string text, string speaker, bool fromMic, DateOnly day, string myName)
    {
        var said = Regex.Replace(text ?? "", @"\s+", " ").Trim();
        var hint = LineHints.Read(said, day);
        var title = said;
        string owner;
        if (hint.Owner is "me")
        {
            // "I'll", "main kar dunga": whoever said it.
            owner = fromMic || speaker.Length == 0 ? "me" : speaker;
        }
        else if (hint.Owner is { Length: > 0 } named)
        {
            owner = named;
        }
        else if (Addressed().Match(said) is { Success: true } m && !IsWord(m.Groups["name"].Value))
        {
            owner = m.Groups["name"].Value;
            title = said[m.Length..];
        }
        else
        {
            owner = "me";
        }

        if (myName.Length > 0 && owner.Equals(myName, StringComparison.OrdinalIgnoreCase))
        {
            owner = "me";
        }

        title = title.Trim().TrimEnd('.', '!', '?', '।', ',', ';', ' ');
        if (title.Length > 0)
        {
            title = char.ToUpperInvariant(title[0]) + title[1..];
        }

        return new LineTodoDraft(
            title.Length > MaxTitle ? title[..(MaxTitle - 1)].TrimEnd() + "…" : title,
            owner,
            hint.Due,
            hint.Priority ?? Priorities.None,
            said.Length > MaxEvidence ? said[..(MaxEvidence - 1)].TrimEnd() + "…" : said);
    }

    // "Okay", "Yes", "So" followed by a comma are not names.
    private static bool IsWord(string name) => name.ToLowerInvariant() is "okay" or "ok" or "yes" or "no" or "so" or "and" or "but" or "haan" or
        "nahi" or "accha" or "acha" or "theek" or "ji" or "sir" or "madam" or "guys" or "team" or "please" or "hello" or "hi" or "well" or "now" or "ab" or "toh";

    // A capitalised first word, then a comma: "Priya, client ko update bhej dena".
    [GeneratedRegex(@"^(?<name>\p{Lu}\p{Ll}{1,20}),\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Addressed();
}
