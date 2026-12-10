using SvaraSaar.Data;

namespace SvaraSaar.Integrations;

/// <summary>
/// Pulls the user's calendar from its private ICS address into the encrypted database: yesterday to a week
/// ahead. The address is a secret (anyone with it can read the calendar), so it lives in the DPAPI secret
/// store, not in settings.json.
/// </summary>
public sealed class CalendarSync(HttpClient http, CalendarStore store)
{
    public const string SecretName = "calendar-ics";

    public async Task<int> SyncAsync(Uri icsUrl, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(icsUrl);
        // Outlook and Google give webcal:// links; they are plain HTTPS underneath.
        var url = icsUrl.Scheme == "webcal" ? new UriBuilder(icsUrl) { Scheme = Uri.UriSchemeHttps, Port = -1 }.Uri : icsUrl;
        var ics = await http.GetStringAsync(url, cancellationToken).ConfigureAwait(false);
        var from = now.AddDays(-1);
        var to = now.AddDays(7);
        var events = IcsCalendar.Parse(ics, from, to);
        store.Replace(from, to, events.Select(e => new Meeting(e.Uid, e.Start, e.End, e.Title, e.Attendees, e.Organizer, e.Location)));
        return events.Count;
    }
}
