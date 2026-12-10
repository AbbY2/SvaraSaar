using System.Globalization;
using System.Text.RegularExpressions;
using SvaraSaar.Core.Model;

namespace SvaraSaar.Core.Text;

/// <summary>What one typed line means: the to-do, and the date, time, person and priority found in it.</summary>
public sealed record QuickTodoResult(string Title, DateOnly? Due, DateTimeOffset? RemindAt, string Owner, string Priority)
{
    /// <summary>"Due Fri 20 Nov · reminder 17:00 · waiting on Ravi · P1", for the preview under the box.</summary>
    public string Describe()
    {
        var bits = new List<string>();
        if (Due is { } due)
        {
            bits.Add("due " + due.ToString("ddd d MMM", CultureInfo.InvariantCulture));
        }

        if (RemindAt is { } at)
        {
            bits.Add("reminder " + at.ToString("ddd d MMM HH:mm", CultureInfo.InvariantCulture));
        }

        if (!string.Equals(Owner, "me", StringComparison.OrdinalIgnoreCase))
        {
            bits.Add("waiting on " + Owner);
        }

        if (Priority != Priorities.None)
        {
            bits.Add(Priority);
        }

        return bits.Count == 0 ? "no date (add one: \"friday\", \"kal 10 baje\", \"in 2 hours\")" : string.Join(" · ", bits);
    }
}

/// <summary>
/// Reads a quick to-do typed in one line, in English or romanised Hindi: "Send the payment key to Ravi kal 10 baje",
/// "Review the PR friday tak", "Call Meera in 2 hours", "@Priya clean the logs monday P1". Days: today/aaj,
/// tomorrow/kal, parso, weekday names (English, short, or somvar…ravivar), next week, in N days / N din mein,
/// "20 Nov" or "20/11". Times: 5pm, 17:30, 10 baje, morning/subah, afternoon/dopahar, evening/shaam, tonight/raat,
/// in N hours/minutes. A time sets a reminder (and the due day); a day alone sets the due date. "@Name" sets who it
/// waits on; P0…P3 the priority. What was understood is taken out of the title. Pure, so it can be tested.
/// </summary>
public static partial class QuickTodo
{
    private static readonly string[] Weekdays = ["sunday", "monday", "tuesday", "wednesday", "thursday", "friday", "saturday"];
    private static readonly string[] HindiWeekdays = ["ravivar", "somvar", "mangalvar", "budhvar", "guruvar", "shukravar", "shanivar"];
    private static readonly string[] Months = ["jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"];

    public static QuickTodoResult Parse(string text, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(text);
        var line = " " + text.Trim() + " ";
        var today = DateOnly.FromDateTime(now.DateTime);
        DateOnly? day = null;
        TimeOnly? time = null;
        DateTimeOffset? exact = null;
        var owner = "me";
        var priority = Priorities.None;

        // In N hours / minutes (an exact moment): "in 2 hours", "2 ghante mein", "in 30 min".
        line = Take(line, InRelativeTime(), m =>
        {
            var n = int.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture);
            exact = m.Groups["unit"].Value.StartsWith("m", StringComparison.OrdinalIgnoreCase) ? now.AddMinutes(n) : now.AddHours(n);
        });

        // In N days: "in 3 days", "3 din mein".
        line = Take(line, InDays(), m => day = today.AddDays(int.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture)));

        // Named days.
        line = Take(line, DayAfterTomorrow(), _ => day = today.AddDays(2));
        line = Take(line, Tomorrow(), _ => day = today.AddDays(1));
        line = Take(line, Today(), _ => day = today);
        line = Take(line, NextWeek(), _ => day = Next(today, DayOfWeek.Monday, sameDayCounts: false));
        line = Take(line, Weekday(), m =>
        {
            var w = m.Groups["day"].Value.ToLowerInvariant();
            var index = Array.FindIndex(Weekdays, d => d.StartsWith(w[..3], StringComparison.Ordinal) && (w.Length <= 3 || d.StartsWith(w, StringComparison.Ordinal) || w.StartsWith(d[..3], StringComparison.Ordinal)));
            if (index < 0)
            {
                index = Array.FindIndex(HindiWeekdays, d => d == w);
            }

            if (index >= 0)
            {
                day = Next(today, (DayOfWeek)index, sameDayCounts: true);
            }
        });

        // Dates: "20 Nov", "Nov 20", "20/11".
        line = Take(line, DayMonth(), m => day = DateIn(today, int.Parse(m.Groups["d"].Value, CultureInfo.InvariantCulture), Month(m.Groups["m"].Value)));
        line = Take(line, MonthDay(), m => day = DateIn(today, int.Parse(m.Groups["d"].Value, CultureInfo.InvariantCulture), Month(m.Groups["m"].Value)));
        line = Take(line, Slashed(), m => day = DateIn(today, int.Parse(m.Groups["d"].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups["m"].Value, CultureInfo.InvariantCulture)));

        // Clock times: "at 5pm", "5:30 pm", "17:30", "10 baje".
        line = Take(line, ClockTime(), m =>
        {
            var h = int.Parse(m.Groups["h"].Value, CultureInfo.InvariantCulture);
            var min = m.Groups["min"].Success ? int.Parse(m.Groups["min"].Value, CultureInfo.InvariantCulture) : 0;
            var ampm = m.Groups["ampm"].Value.ToLowerInvariant();
            if (ampm.StartsWith('p') && h < 12)
            {
                h += 12;
            }
            else if (ampm.StartsWith('a') && h == 12)
            {
                h = 0;
            }
            else if (ampm.Length == 0 && m.Groups["baje"].Success && h is >= 1 and <= 7)
            {
                h += 12;     // "4 baje" at work means 4 in the afternoon
            }

            if (h <= 23 && min <= 59)
            {
                time = new TimeOnly(h, min);
            }
        });

        // Parts of the day.
        line = Take(line, PartOfDay(), m => time = m.Groups["p"].Value.ToLowerInvariant() switch
        {
            "morning" or "subah" => new TimeOnly(9, 30),
            "afternoon" or "dopahar" => new TimeOnly(14, 0),
            "evening" or "shaam" or "sham" => new TimeOnly(18, 0),
            _ => new TimeOnly(20, 0),     // tonight, raat
        });

        line = Take(line, Person(), m => owner = m.Groups["name"].Value);
        line = Take(line, PriorityTag(), m => priority = m.Groups["p"].Value.ToUpperInvariant().Replace("0-", "0-", StringComparison.Ordinal));
        if (!Priorities.IsValid(priority))
        {
            priority = Priorities.None;
        }

        DateTimeOffset? remind = exact;
        DateOnly? due = day;
        if (exact is null && time is { } t)
        {
            var on = day ?? today;
            var at = new DateTimeOffset(on.ToDateTime(t), now.Offset);
            if (day is null && at <= now)
            {
                at = at.AddDays(1);     // "5pm" typed at 6pm means tomorrow
            }

            remind = at;
            due = DateOnly.FromDateTime(at.DateTime);
        }
        else if (exact is { } e)
        {
            due = DateOnly.FromDateTime(e.DateTime);
        }

        var title = Tidy(line);
        return new QuickTodoResult(title.Length == 0 ? text.Trim() : title, due, remind, owner, priority);
    }

    /// <summary>Use the last match: dates and times usually come at the end ("Saturday wala demo saturday").</summary>
    private static string Take(string line, Regex pattern, Action<Match> use)
    {
        var matches = pattern.Matches(line);
        if (matches.Count == 0)
        {
            return line;
        }

        var m = matches[^1];

        use(m);
        return line[..m.Index] + " " + line[(m.Index + m.Length)..];
    }

    private static DateOnly Next(DateOnly from, DayOfWeek day, bool sameDayCounts)
    {
        var ahead = ((int)day - (int)from.DayOfWeek + 7) % 7;
        return from.AddDays(ahead == 0 && !sameDayCounts ? 7 : ahead);
    }

    private static int Month(string name) => Array.FindIndex(Months, m => name.StartsWith(m, StringComparison.OrdinalIgnoreCase)) + 1;

    /// <summary>The next such date from today (a date already past this year means next year).</summary>
    private static DateOnly? DateIn(DateOnly today, int dayOfMonth, int month)
    {
        if (month is < 1 or > 12 || dayOfMonth < 1 || dayOfMonth > DateTime.DaysInMonth(today.Year, month))
        {
            return null;
        }

        var d = new DateOnly(today.Year, month, dayOfMonth);
        return d < today ? d.AddYears(1) : d;
    }

    /// <summary>The title without the words that were understood and the little words left around them.</summary>
    private static string Tidy(string line)
    {
        var t = Spaces().Replace(line, " ").Trim();
        for (var i = 0; i < 3; i++)
        {
            t = Dangling().Replace(t, "").Trim();
        }

        t = t.TrimEnd(',', ';', '-', '·').Trim();
        return t.Length > 0 ? char.ToUpper(t[0], CultureInfo.InvariantCulture) + t[1..] : t;
    }

    [GeneratedRegex(@"\b(?:in\s+(?<n>\d{1,3})\s*(?<unit>hours?|hrs?|h|minutes?|mins?|m)|(?<n>\d{1,3})\s*(?<unit>ghante|ghanta|minute|min)\s+(?:mein|me|baad))\b", RegexOptions.IgnoreCase)]
    private static partial Regex InRelativeTime();

    [GeneratedRegex(@"\b(?:in\s+(?<n>\d{1,3})\s+days?|(?<n>\d{1,3})\s+din\s+(?:mein|me|baad))\b", RegexOptions.IgnoreCase)]
    private static partial Regex InDays();

    [GeneratedRegex(@"\b(?:by\s+|before\s+|on\s+)?(?:day\s+after\s+tomorrow|parso|parson)(?:\s+tak)?\b", RegexOptions.IgnoreCase)]
    private static partial Regex DayAfterTomorrow();

    [GeneratedRegex(@"\b(?:by\s+|before\s+)?(?:tomorrow|tmrw|tmr|kal)(?:\s+tak)?\b", RegexOptions.IgnoreCase)]
    private static partial Regex Tomorrow();

    [GeneratedRegex(@"\b(?:by\s+|before\s+)?(?:today|aaj)(?:\s+(?:hi|tak))?\b", RegexOptions.IgnoreCase)]
    private static partial Regex Today();

    [GeneratedRegex(@"\b(?:by\s+)?(?:next\s+week|agle\s+hafte)(?:\s+tak)?\b", RegexOptions.IgnoreCase)]
    private static partial Regex NextWeek();

    [GeneratedRegex(@"\b(?:by\s+|before\s+|on\s+|this\s+|next\s+)?(?<day>monday|tuesday|wednesday|thursday|friday|saturday|sunday|mon|tue|tues|wed|thu|thur|thurs|fri|sat|sun|somvar|mangalvar|budhvar|guruvar|shukravar|shanivar|ravivar)(?:\s+(?:tak|ko))?\b", RegexOptions.IgnoreCase)]
    private static partial Regex Weekday();

    [GeneratedRegex(@"\b(?:by\s+|on\s+|before\s+)?(?<d>\d{1,2})(?:st|nd|rd|th)?\s+(?<m>jan|feb|mar|apr|may|jun|jul|aug|sep|sept|oct|nov|dec)[a-z]*(?:\s+tak)?\b", RegexOptions.IgnoreCase)]
    private static partial Regex DayMonth();

    [GeneratedRegex(@"\b(?:by\s+|on\s+|before\s+)?(?<m>jan|feb|mar|apr|may|jun|jul|aug|sep|sept|oct|nov|dec)[a-z]*\s+(?<d>\d{1,2})(?:st|nd|rd|th)?(?:\s+tak)?\b", RegexOptions.IgnoreCase)]
    private static partial Regex MonthDay();

    [GeneratedRegex(@"\b(?:by\s+|on\s+)?(?<d>\d{1,2})/(?<m>\d{1,2})(?:\s+tak)?\b", RegexOptions.IgnoreCase)]
    private static partial Regex Slashed();

    [GeneratedRegex(@"(?:\bat\s+)?\b(?<h>\d{1,2})(?::(?<min>\d{2}))?\s*(?:(?<ampm>am|pm|a\.m\.|p\.m\.)|(?<baje>\s*baje))(?:\s+tak)?\b|(?:\bat\s+)?\b(?<h>[01]?\d|2[0-3]):(?<min>[0-5]\d)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ClockTime();

    [GeneratedRegex(@"\b(?:in\s+the\s+|this\s+)?(?<p>morning|afternoon|evening|tonight|subah|dopahar|shaam|sham|raat)(?:\s+(?:ko|tak))?\b", RegexOptions.IgnoreCase)]
    private static partial Regex PartOfDay();

    [GeneratedRegex(@"(?:^|\s)@(?<name>[\p{L}][\p{L}.'-]{0,40})", RegexOptions.IgnoreCase)]
    private static partial Regex Person();

    [GeneratedRegex(@"\b(?<p>p0-[123]|p[0-3])\b", RegexOptions.IgnoreCase)]
    private static partial Regex PriorityTag();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    /// <summary>Little words left at the end once a date or time is taken out: "by", "on", "at", "tak", "ko".</summary>
    [GeneratedRegex(@"(?:\s|^)(?:by|on|at|before|till|until|tak|ko|for)$", RegexOptions.IgnoreCase)]
    private static partial Regex Dangling();
}
