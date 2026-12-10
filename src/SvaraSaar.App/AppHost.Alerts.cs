using SvaraSaar.Core;
using SvaraSaar.Core.Model;
using SvaraSaar.Core.Text;
using SvaraSaar.Data;

namespace SvaraSaar.App;

/// <summary>"Someone said your name": watched words in what others say during a live call.</summary>
public sealed partial class AppHost
{
    private WatchWords? _watch;
    private string _watchKey = "";

    /// <summary>
    /// A line was written down (worker thread). Alert when it is someone else on the call, said just now in a call
    /// being noted (not an imported recording), and it has a watched word that has not alerted in the last minute.
    /// </summary>
    private void CheckWatchWords(Segment line)
    {
        var now = DateTimeOffset.UtcNow;
        if (line.Source != AudioSourceKind.Call || Session?.Listening != true || now - line.EndedAt > TimeSpan.FromMinutes(2))
        {
            return;
        }

        var alerts = Settings.Alerts;
        var key = $"{alerts.OnMyName}|{Settings.Notes.MyName}|{alerts.Words}";
        if (_watch is null || key != _watchKey)
        {
            _watch = new WatchWords(WatchWords.From(Settings.Notes.MyName, alerts.OnMyName, alerts.Words));
            _watchKey = key;
        }

        if (_watch.Alert(line.Text, now) is not { } word)
        {
            return;
        }

        var who = line.SpeakerId is { } id && _pipelineDb is not null ? new SpeakerStore(_pipelineDb).Get(id)?.Name : null;
        var app = Session?.Meeting?.AppName is { } a ? $" in the {MeetingInsights.AppName(a)} call" : "";
        var mine = WatchWords.From(Settings.Notes.MyName, true, "").Contains(word, StringComparer.OrdinalIgnoreCase);
        var title = mine ? $"{who ?? "Someone"} said your name{app}" : $"“{word}” was said{app}" + (who is null ? "" : $" by {who}");
        var text = line.Text.Trim();
        Events.Log("watch_word_heard", word);
        Notify?.Invoke(title, text.Length > 200 ? text[..199] + "…" : text);
    }
}
