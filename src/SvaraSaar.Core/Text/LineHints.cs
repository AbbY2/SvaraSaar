using System.Globalization;
using System.Text.RegularExpressions;

namespace SvaraSaar.Core.Text;

/// <summary>What one heard line suggests before any AI notes exist: priority, due date and who will do it.</summary>
public sealed record LineHint(string? Priority, DateOnly? Due, string? Owner, bool Promise)
{
    public bool IsEmpty => Priority is null && Due is null && Owner is null;

    /// <summary>Short text for a chip, for example "P0 · due Fri 13 Nov · Meera".</summary>
    public string Describe()
    {
        var parts = new List<string>();
        if (Priority is not null)
        {
            parts.Add(Priority);
        }

        if (Due is { } d)
        {
            parts.Add("due " + d.ToString("ddd d MMM", CultureInfo.InvariantCulture));
        }

        if (Owner is not null)
        {
            parts.Add(Owner == "me" ? (Promise ? "you promised" : "you") : (Promise ? Owner + " promised" : Owner));
        }

        return string.Join(" · ", parts);
    }
}

/// <summary>
/// Instant, offline hints on the live transcript (PA's line hints): urgency words and P0/P1 labels, due dates
/// ("aaj", "kal tak", "by Friday", "Friday tak", "EOD", "next week", "agle hafte"), and the owner of a promise
/// ("I'll", "main kar dunga", "Meera will", "Ravi karega"). Hints only: AI notes decide later, from the whole talk.
/// </summary>
public static partial class LineHints
{
    private static readonly (string Word, DayOfWeek Day)[] Days =
    [
        ("monday", DayOfWeek.Monday), ("tuesday", DayOfWeek.Tuesday), ("wednesday", DayOfWeek.Wednesday), ("thursday", DayOfWeek.Thursday),
        ("friday", DayOfWeek.Friday), ("saturday", DayOfWeek.Saturday), ("sunday", DayOfWeek.Sunday),
        ("somvar", DayOfWeek.Monday), ("mangalvar", DayOfWeek.Tuesday), ("budhvar", DayOfWeek.Wednesday), ("guruvar", DayOfWeek.Thursday),
        ("shukravar", DayOfWeek.Friday), ("shanivar", DayOfWeek.Saturday), ("ravivar", DayOfWeek.Sunday),
    ];

    private static readonly HashSet<string> NotNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "it", "this", "that", "we", "they", "he", "she", "you", "who", "which", "there", "what", "team", "someone", "everyone",
        "yeh", "ye", "woh", "wo", "kaun", "koi", "sab", "hum", "aap", "tum", "phir", "toh", "to", "ab", "kal", "aaj", "fir", "but", "and", "so",
    };

    public static LineHint Read(string? text, DateOnly today)
    {
        var t = (text ?? "").Trim();
        if (t.Length == 0)
        {
            return new LineHint(null, null, null, false);
        }

        var lower = t.ToLowerInvariant();
        var (owner, promise) = Owner(t, lower);
        return new LineHint(Priority(lower), Due(lower, today), owner, promise);
    }

    private static string? Priority(string q)
    {
        if (Explicit().Match(q) is { Success: true } m)
        {
            return "P" + (m.Groups["n"].Value is "zero" ? "0" : m.Groups["n"].Value);
        }

        if (Critical().IsMatch(q))
        {
            return "P0";
        }

        return Urgent().IsMatch(q) ? "P1" : null;
    }

    private static DateOnly? Due(string q, DateOnly today)
    {
        if (Today().IsMatch(q))
        {
            return today;
        }

        if (Tomorrow().IsMatch(q))
        {
            return today.AddDays(1);
        }

        if (DayAfter().IsMatch(q))
        {
            return today.AddDays(2);
        }

        if (NextWeek().IsMatch(q))
        {
            return today.AddDays(7 - (((int)today.DayOfWeek + 6) % 7));   // next Monday
        }

        if (EndOfWeek().IsMatch(q))
        {
            return Next(today, DayOfWeek.Friday);
        }

        foreach (var (word, day) in Days)
        {
            // "by Friday", "Friday tak", "Friday ko", "on Friday", "till Friday", "before Friday", "next Friday".
            if (Regex.IsMatch(q, $@"\b(?:by|till|until|before|on|next|this)\s+{word}\b|\b{word}\s+(?:tak|ko|se pehle|tk|morning|evening|eod)\b",
                    RegexOptions.CultureInvariant))
            {
                // The coming one (today counts); "next Friday" said on a Friday means a week later.
                var next = Next(today, day);
                return next == today && Regex.IsMatch(q, $@"\bnext\s+{word}\b", RegexOptions.CultureInvariant) ? next.AddDays(7) : next;
            }
        }

        return null;
    }

    /// <summary>The next <paramref name="day"/> on or after today.</summary>
    private static DateOnly Next(DateOnly today, DayOfWeek day) => today.AddDays(((int)day - (int)today.DayOfWeek + 7) % 7);

    private static (string? Owner, bool Promise) Owner(string original, string lower)
    {
        if (Mine().IsMatch(lower))
        {
            return ("me", true);
        }

        if (TheirsEnglish().Match(original) is { Success: true } en && !NotNames.Contains(en.Groups["name"].Value))
        {
            return (en.Groups["name"].Value, true);
        }

        if (TheirsHinglish().Match(original) is { Success: true } hi && !NotNames.Contains(hi.Groups["name"].Value))
        {
            return (hi.Groups["name"].Value, true);
        }

        return (null, false);
    }

    [GeneratedRegex(@"\bp\s?-?(?<n>[0-3]|zero)\b", RegexOptions.CultureInvariant)]
    private static partial Regex Explicit();

    [GeneratedRegex(@"\b(?:critical|blocker|showstopper|sev\s?1|prod(?:uction)?\s+(?:down|issue|bug)|site\s+down|customer\s+escalation)\b", RegexOptions.CultureInvariant)]
    private static partial Regex Critical();

    [GeneratedRegex(@"\b(?:urgent|urgently|asap|as soon as possible|immediately|high priority|top priority|jaldi|turant|abhi ke abhi|fauran)\b", RegexOptions.CultureInvariant)]
    private static partial Regex Urgent();

    // Only deadline phrases: plain "today" / "aaj" is in too many ordinary lines ("today's meeting").
    [GeneratedRegex(@"\b(?:(?:by|before|till|until)\s+today|today\s+itself|eod|end of (?:the )?day|by tonight|aaj\s+tak|aaj\s+hi|aaj\s+shaam(?:\s+tak)?|आज\s+तक)\b", RegexOptions.CultureInvariant)]
    private static partial Regex Today();

    // Plain "kal" also means yesterday, so it counts only with "tak", "subah", "shaam" or a future verb.
    [GeneratedRegex(@"\b(?:tomorrow|by tomorrow|kal\s+(?:tak|subah|shaam|morning|evening|eod|karunga|karungi|kar\s+dunga|kar\s+dungi|bhej\s+dunga|bhej\s+dungi|de\s+dunga|de\s+dungi))\b", RegexOptions.CultureInvariant)]
    private static partial Regex Tomorrow();

    [GeneratedRegex(@"\b(?:day after tomorrow|parso|parson)\b", RegexOptions.CultureInvariant)]
    private static partial Regex DayAfter();

    [GeneratedRegex(@"\b(?:next week|agle hafte|agle week|next sprint)\b", RegexOptions.CultureInvariant)]
    private static partial Regex NextWeek();

    [GeneratedRegex(@"\b(?:end of (?:the )?week|this week|eow|week end tak|is hafte)\b", RegexOptions.CultureInvariant)]
    private static partial Regex EndOfWeek();

    [GeneratedRegex(@"\b(?:i'll|i will|i can|i'm going to|let me|leave it to me|i'll take|main\s+(?:kar|dekh|bhej|de|check)\s*(?:dunga|dungi|leta|leti|lunga|lungi|karta|karti)|mai\s+(?:kar|dekh|bhej|check)\s*(?:dunga|dungi|leta|leti|lunga|lungi)|kar\s+dunga|kar\s+dungi|dekh\s+lunga|dekh\s+lungi|bhej\s+dunga|bhej\s+dungi|karta\s+hoon|karti\s+hoon|mera\s+kaam)\b", RegexOptions.CultureInvariant)]
    private static partial Regex Mine();

    [GeneratedRegex(@"\b(?<name>[A-Z][a-z]{1,20})\s+(?:will|is going to|can you|please|to)\s+(?:fix|send|check|share|do|update|look|handle|deploy|test|review|call|write|prepare|follow)", RegexOptions.CultureInvariant)]
    private static partial Regex TheirsEnglish();

    [GeneratedRegex(@"\b(?<name>[A-Z][a-z]{1,20})\s+(?:\w+\s+){0,3}?(?:karega|karegi|dekhega|dekhegi|bhejega|bhejegi|check\s+karega|check\s+karegi|fix\s+karega|fix\s+karegi|kar\s+dega|kar\s+degi|dekh\s+lega|dekh\s+legi)\b", RegexOptions.CultureInvariant)]
    private static partial Regex TheirsHinglish();
}
