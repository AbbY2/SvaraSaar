using System.Globalization;
using System.Text;

namespace SvaraSaar.Integrations;

/// <summary>One meeting occurrence from a calendar.</summary>
public sealed record CalendarEvent(string Uid, DateTimeOffset Start, DateTimeOffset End, string Title, IReadOnlyList<string> Attendees, string? Organizer, string? Location);

/// <summary>
/// Reads an iCalendar (ICS) feed, the private calendar address that Outlook and Google Calendar both offer, so no
/// sign-in or app registration is needed. Handles folded lines, UTC / TZID (Windows or IANA) / floating times,
/// all-day events, and the recurrence rules meetings use (DAILY or WEEKLY with INTERVAL, BYDAY, COUNT, UNTIL),
/// EXDATE and moved occurrences (RECURRENCE-ID). Cancelled events are skipped.
/// </summary>
public static class IcsCalendar
{
    /// <summary>Occurrences that overlap [from, to).</summary>
    public static IReadOnlyList<CalendarEvent> Parse(string ics, DateTimeOffset from, DateTimeOffset to, TimeZoneInfo? local = null)
    {
        ArgumentNullException.ThrowIfNull(ics);
        local ??= TimeZoneInfo.Local;
        var raw = ReadEvents(Unfold(ics)).ToList();
        var moved = raw.Where(e => e.ContainsKey("RECURRENCE-ID")).ToList();
        var result = new List<CalendarEvent>();
        foreach (var e in raw.Where(e => !e.ContainsKey("RECURRENCE-ID")))
        {
            if (Value(e, "STATUS") == "CANCELLED" || !e.TryGetValue("DTSTART", out var startProp))
            {
                continue;
            }

            var start = When(startProp, local);
            var end = e.TryGetValue("DTEND", out var endProp) ? When(endProp, local) : start.AddHours(1);
            var length = end - start;
            var uid = Value(e, "UID") ?? Guid.NewGuid().ToString();
            var exdates = e.Where(kv => kv.Key.StartsWith("EXDATE", StringComparison.Ordinal))
                .SelectMany(kv => kv.Value.Value.Split(',').Select(v => When(kv.Value with { Value = v }, local))).ToHashSet();
            var overrides = moved.Where(m => Value(m, "UID") == uid).ToDictionary(m => When(m["RECURRENCE-ID"], local));

            foreach (var occurrence in Occurrences(e, start, Zone(startProp, local), to))
            {
                if (exdates.Contains(occurrence))
                {
                    continue;
                }

                var source = overrides.TryGetValue(occurrence, out var o) ? o : e;
                var s = source == e ? occurrence : When(source["DTSTART"], local);
                var en = source == e ? occurrence + length : source.TryGetValue("DTEND", out var oe) ? When(oe, local) : s + length;
                if (en > from && s < to && Value(source, "STATUS") != "CANCELLED")
                {
                    result.Add(new CalendarEvent(uid, s, en, Unescape(Value(source, "SUMMARY")) ?? "(no title)", Attendees(source),
                        Name(source.GetValueOrDefault("ORGANIZER")), Unescape(Value(source, "LOCATION"))));
                }
            }
        }

        return [.. result.OrderBy(r => r.Start)];
    }

    private sealed record Prop(string Value, IReadOnlyDictionary<string, string> Params);

    /// <summary>
    /// Occurrences keep the series' wall-clock time in its own time zone, so a 10:00 New York meeting stays at
    /// 10:00 New York time after a daylight-saving change.
    /// </summary>
    private static IEnumerable<DateTimeOffset> Occurrences(Dictionary<string, Prop> e, DateTimeOffset start, TimeZoneInfo zone, DateTimeOffset to)
    {
        if (!e.TryGetValue("RRULE", out var rule))
        {
            yield return start;
            yield break;
        }

        var parts = rule.Value.Split(';').Select(p => p.Split('=', 2)).Where(p => p.Length == 2).ToDictionary(p => p[0], p => p[1]);
        var freq = parts.GetValueOrDefault("FREQ");
        var interval = int.TryParse(parts.GetValueOrDefault("INTERVAL"), NumberStyles.None, CultureInfo.InvariantCulture, out var i) ? Math.Max(1, i) : 1;
        var count = int.TryParse(parts.GetValueOrDefault("COUNT"), NumberStyles.None, CultureInfo.InvariantCulture, out var c) ? c : int.MaxValue;
        DateTimeOffset? until = parts.TryGetValue("UNTIL", out var u) ? When(new Prop(u, new Dictionary<string, string>()), TimeZoneInfo.Utc) : null;
        var days = parts.TryGetValue("BYDAY", out var byday)
            ? byday.Split(',').Select(d => d[^2..] switch
            {
                "MO" => DayOfWeek.Monday, "TU" => DayOfWeek.Tuesday, "WE" => DayOfWeek.Wednesday, "TH" => DayOfWeek.Thursday,
                "FR" => DayOfWeek.Friday, "SA" => DayOfWeek.Saturday, _ => DayOfWeek.Sunday,
            }).ToHashSet()
            : [start.DayOfWeek];
        if (freq is not ("DAILY" or "WEEKLY"))
        {
            yield return start;                                      // monthly/yearly meetings: first occurrence only
            yield break;
        }

        var emitted = 0;
        var wall = TimeZoneInfo.ConvertTime(start, zone).DateTime;
        var weekStart = wall.Date.AddDays(-(((int)wall.DayOfWeek + 6) % 7));   // Monday of the first week
        for (var k = 0; ; k++)
        {
            var w = wall.AddDays(k);
            var day = new DateTimeOffset(w, zone.GetUtcOffset(w));
            if (day >= to || emitted >= count)
            {
                yield break;
            }

            if (until is { } limit && day > limit)
            {
                yield break;
            }

            var include = freq == "DAILY"
                ? k % interval == 0
                : days.Contains(w.DayOfWeek) && ((w.Date - weekStart).Days / 7) % interval == 0;
            if (include)
            {
                emitted++;
                yield return day;
            }
        }
    }

    /// <summary>The time zone a DTSTART is written in: UTC, its TZID, or the PC's zone for floating and all-day times.</summary>
    private static TimeZoneInfo Zone(Prop p, TimeZoneInfo local)
    {
        if (p.Value.Trim().EndsWith('Z'))
        {
            return TimeZoneInfo.Utc;
        }

        if (p.Params.TryGetValue("TZID", out var tzid))
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(tzid.Trim('"'));
            }
            catch (TimeZoneNotFoundException)
            {
            }
        }

        return local;
    }

    private static DateTimeOffset When(Prop p, TimeZoneInfo local)
    {
        var v = p.Value.Trim();
        if (v.Length == 8)                                          // all-day: VALUE=DATE
        {
            var d = DateTime.ParseExact(v, "yyyyMMdd", CultureInfo.InvariantCulture);
            return new DateTimeOffset(d, local.GetUtcOffset(d));
        }

        var utc = v.EndsWith('Z');
        var t = DateTime.ParseExact(v.TrimEnd('Z'), "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture);
        if (utc)
        {
            return new DateTimeOffset(t, TimeSpan.Zero);
        }

        var zone = local;
        if (p.Params.TryGetValue("TZID", out var tzid))
        {
            try
            {
                zone = TimeZoneInfo.FindSystemTimeZoneById(tzid.Trim('"'));   // Windows ("India Standard Time") or IANA ("Asia/Kolkata")
            }
            catch (TimeZoneNotFoundException)
            {
            }
        }

        return new DateTimeOffset(t, zone.GetUtcOffset(t));
    }

    private static IReadOnlyList<string> Attendees(Dictionary<string, Prop> e) =>
        [.. e.Where(kv => kv.Key.StartsWith("ATTENDEE", StringComparison.Ordinal)).Select(kv => Name(kv.Value)).OfType<string>().Distinct()];

    private static string? Name(Prop? p) =>
        p is null ? null : p.Params.TryGetValue("CN", out var cn) ? cn.Trim('"') : p.Value.Replace("mailto:", "", StringComparison.OrdinalIgnoreCase);

    private static string? Value(Dictionary<string, Prop> e, string key) => e.TryGetValue(key, out var p) ? p.Value : null;

    private static string? Unescape(string? s) =>
        s?.Replace("\\n", " ", StringComparison.OrdinalIgnoreCase).Replace("\\,", ",", StringComparison.Ordinal)
          .Replace("\\;", ";", StringComparison.Ordinal).Replace("\\\\", "\\", StringComparison.Ordinal);

    private static IEnumerable<string> Unfold(string ics)
    {
        var sb = new StringBuilder();
        foreach (var line in ics.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            if (line.StartsWith(' ') || line.StartsWith('\t'))
            {
                sb.Append(line, 1, line.Length - 1);
                continue;
            }

            if (sb.Length > 0)
            {
                yield return sb.ToString();
            }

            sb.Clear().Append(line);
        }

        if (sb.Length > 0)
        {
            yield return sb.ToString();
        }
    }

    private static IEnumerable<Dictionary<string, Prop>> ReadEvents(IEnumerable<string> lines)
    {
        Dictionary<string, Prop>? current = null;
        var n = 0;
        foreach (var line in lines)
        {
            if (line == "BEGIN:VEVENT")
            {
                current = [];
                continue;
            }

            if (line == "END:VEVENT" && current is not null)
            {
                yield return current;
                current = null;
                continue;
            }

            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (current is null || colon <= 0)
            {
                continue;
            }

            var head = line[..colon].Split(';');
            var name = head[0].ToUpperInvariant();
            var parameters = head.Skip(1).Select(h => h.Split('=', 2)).Where(h => h.Length == 2).ToDictionary(h => h[0].ToUpperInvariant(), h => h[1]);
            var key = name is "ATTENDEE" or "EXDATE" ? $"{name}#{n++}" : name;   // several attendees and exdates
            current[key] = new Prop(line[(colon + 1)..], parameters);
        }
    }
}
