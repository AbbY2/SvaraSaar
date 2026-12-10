using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SvaraSaar.Core;

namespace SvaraSaar.App.Pages;

/// <summary>One row of a bar list: label, bar (0 to 1 of the largest) and the value written out.</summary>
public sealed record BarItem(string Label, double Ratio, string Value, Brush Fill)
{
    public override string ToString() => $"{Label}: {Value}";
}

/// <summary>A meeting in "Longest meetings": opens on the Meetings page.</summary>
public sealed record LongMeetingItem(long Id, string Title, string Meta)
{
    public override string ToString() => $"{Title}, {Meta}";
}

/// <summary>Insights: meeting time per day, who talked how much, which call apps, the longest meetings.</summary>
public sealed partial class InsightsPage : HostPage
{
    public InsightsPage()
    {
        InitializeComponent();
    }

    /// <summary>The days a range covers, weeks starting on Monday.</summary>
    internal static (DateOnly From, DateOnly To, string Name) Range(int index, DateOnly today)
    {
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        return index switch
        {
            1 => (monday.AddDays(-7), monday.AddDays(-1), "last week"),
            2 => (today.AddDays(-29), today, "the last 30 days"),
            _ => (monday, monday.AddDays(6), "this week"),
        };
    }

    protected override void Refresh()
    {
        var (from, to, name) = Range(RangeBox.SelectedIndex, DateOnly.FromDateTime(DateTime.Now));
        var i = Host!.MeetingInsightsFor(from, to);
        var accent = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];
        var me = (Brush)Application.Current.Resources["SvLiveBrush"];
        var muted = (Brush)Application.Current.Resources["TextFillColorTertiaryBrush"];

        StatTime.Text = MeetingInsights.Duration(i.MeetingMinutes);
        StatTimeLabel.Text = i.Meetings == 0 ? "In meetings" : $"In meetings · {MeetingInsights.Duration(i.AverageMinutes)} on average";
        StatMeetings.Text = i.Meetings.ToString(CultureInfo.CurrentCulture);
        StatMeetingsLabel.Text = $"Meetings {name}";
        StatShare.Text = i.Speakers.Count == 0 ? "–" : $"{i.MySpeakingShare:P0}";
        StatTodos.Text = i.TodosFromMeetings.ToString(CultureInfo.CurrentCulture);
        StatTodosLabel.Text = i.TodosFromMeetings == 0 ? "To-dos from meetings" : $"To-dos from meetings · {i.TodosForMe} yours";

        Empty.Visibility = Show(i.Meetings == 0);
        Details.Visibility = Show(i.Meetings > 0);
        if (i.Meetings == 0)
        {
            return;
        }

        var maxDay = Math.Max(1, i.Days.Max(d => d.Minutes));
        // Thirty bars are too many to read: for the 30-day view show only days with meetings.
        var days = i.Days.Count > 7 ? i.Days.Where(d => d.Meetings > 0) : i.Days;
        DayBars.ItemsSource = days.Select(d => new BarItem(
            d.Day.ToString("ddd d MMM", CultureInfo.CurrentCulture), d.Minutes / maxDay,
            d.Meetings == 0 ? "–" : $"{MeetingInsights.Duration(d.Minutes)} · {d.Meetings}", accent)).ToList();
        BusiestText.Text = i.BusiestDay is { } busy
            ? $"Busiest: {busy.Day.ToString("dddd d MMM", CultureInfo.CurrentCulture)}, {MeetingInsights.Duration(busy.Minutes)} in {busy.Meetings} meeting(s)."
            : "";

        var maxTalk = Math.Max(0.1, i.Speakers.Count == 0 ? 0 : i.Speakers.Max(s => s.Minutes));
        SpeakerBars.ItemsSource = i.Speakers.Take(8).Select(s => new BarItem(s.Name, s.Minutes / maxTalk,
            $"{MeetingInsights.Duration(s.Minutes)} · {s.Share:P0}", s.IsMe ? me : s.Name.StartsWith("Others", StringComparison.Ordinal) ? muted : accent)).ToList();

        var maxApp = Math.Max(1, i.Apps.Max(a => a.Minutes));
        AppBars.ItemsSource = i.Apps.Select(a => new BarItem(a.App, a.Minutes / maxApp,
            $"{MeetingInsights.Duration(a.Minutes)} · {a.Meetings}", accent)).ToList();

        Longest.ItemsSource = i.Longest.Select(m => new LongMeetingItem(m.Id, m.Title ?? "(no notes yet)",
            $"{m.StartedAt.ToLocalTime().ToString("ddd d MMM, HH:mm", CultureInfo.CurrentCulture)} · " +
            $"{MeetingInsights.Duration((m.EndedAt - m.StartedAt).TotalMinutes)}" +
            (m.App is { Length: > 0 } app ? $" · {MeetingInsights.AppName(app)}" : ""))).ToList();
    }

    private void OnRange(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded)
        {
            SafeRefresh();
        }
    }

    private void OnOpenMeeting(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is LongMeetingItem m)
        {
            App.CurrentApp.OpenPage("Meetings", new MeetingLink(m.Id));
        }
    }
}
