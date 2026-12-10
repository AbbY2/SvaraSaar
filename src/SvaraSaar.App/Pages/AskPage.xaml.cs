using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using SvaraSaar.Ai;
using SvaraSaar.Data;

namespace SvaraSaar.App.Pages;

/// <summary>A cited source under the answer: day, meeting and the exact words (flagged when not found).</summary>
public sealed record SourceItem(string Header, string Quote, string Glyph, Brush GlyphBrush)
{
    public override string ToString() => $"{Header}: {Quote}";
}

/// <summary>One matching moment, note or to-do.</summary>
public sealed record MomentItem(string Kind, string Header, string Text, string Context, Visibility ContextVisibility, long ConversationId = 0, long? LineId = null)
{
    public static MomentItem From(RecallPassage p)
    {
        var header = p.Day == default ? "" : p.Day.ToString("ddd d MMM yyyy", CultureInfo.CurrentCulture);
        if (p.At is { } at)
        {
            header += " · " + at.ToLocalTime().ToString("HH:mm", CultureInfo.CurrentCulture);
        }

        header += " · " + (p.MeetingTitle ?? (p.ConversationId > 0 ? "untitled meeting" : "no meeting"));
        if (p.Speaker.Length > 0)
        {
            header += " · " + p.Speaker;
        }

        var context = string.Join("\n", p.Context.Where(l => !l.EndsWith(p.Text, StringComparison.Ordinal)));
        return new MomentItem(p.Kind switch { "heard" => "Heard", "note" => "Note", _ => "To-do" }, header, p.Text, context,
            context.Length > 0 ? Visibility.Visible : Visibility.Collapsed, p.ConversationId, p.Kind == "heard" && p.FirstRef > 0 ? p.FirstRef : null);
    }

    public Visibility OpenVisibility => ConversationId > 0 ? Visibility.Visible : Visibility.Collapsed;

    public override string ToString() => $"{Kind}, {Header}: {Text}";
}

/// <summary>Ask across all meetings (v2): a cited answer when a notes model is set, and the matching moments always.</summary>
public sealed partial class AskPage : HostPage
{
    public AskPage()
    {
        InitializeComponent();
    }

    protected override bool FollowsLiveChanges => true;

    /// <summary>Shows whether answers come from meaning and words, or words only (while the model prepares or is off).</summary>
    protected override void Refresh()
    {
        var status = Host!.MeaningStatus;
        MeaningText.Text = Host.MeaningReady
            ? $"Searching by meaning and words (meaning search {status})"
            : status == "off" ? "Searching by words (meaning search is off in Settings)" : $"Searching by words for now (meaning search {status})";
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is string question && question.Length > 0)
        {
            Question.Text = question;
            _ = AskAsync(question);
        }
    }

    private void OnQuestion(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args) => _ = AskAsync(args.QueryText);

    private void OnAskClick(object sender, RoutedEventArgs e) => _ = AskAsync(Question.Text);

    private void OnIdea(object sender, RoutedEventArgs e)
    {
        Question.Text = (string)((Button)sender).Content;
        _ = AskAsync(Question.Text);
    }

    private async Task AskAsync(string question)
    {
        if (string.IsNullOrWhiteSpace(question) || Host is null)
        {
            return;
        }

        var today = DateOnly.FromDateTime(DateTime.Now);
        DateOnly? from = Range.SelectedIndex switch { 1 => today.AddDays(-7), 2 => today.AddDays(-30), 3 => today.AddDays(-90), 4 => DateOnly.MinValue, _ => null };
        DateOnly? to = from is null ? null : today;
        Ideas.Visibility = Visibility.Collapsed;
        Working.Visibility = Visibility.Visible;
        AskButton.IsEnabled = false;
        try
        {
            var answer = await Task.Run(() => Host.AskAllAsync(question.Trim(), from, to)).ConfigureAwait(true);
            Show(answer);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AnswerCard.Visibility = Visibility.Visible;
            ScopeText.Text = "error";
            AnswerText.Text = "Could not answer: " + ex.Message;
            Sources.ItemsSource = null;
        }
        finally
        {
            Working.Visibility = Visibility.Collapsed;
            AskButton.IsEnabled = true;
        }
    }

    private void Show(RecallAnswer answer)
    {
        var ok = (Brush)Application.Current.Resources["AccentTextFillColorPrimaryBrush"];
        var warn = (Brush)Application.Current.Resources["SvWaitBrush"];
        AnswerCard.Visibility = Visibility.Visible;
        ScopeText.Text = answer.Scope.When + (answer.Scope.People.Count > 0 ? " · " + string.Join(", ", answer.Scope.People) : "");
        AnswerText.Text = answer.Answer;
        Sources.ItemsSource = answer.Sources.Select(s => new SourceItem(
            (s.Day == default ? "" : s.Day.ToString("d MMM yyyy", CultureInfo.CurrentCulture) + " · ") + s.Meeting + (s.Found ? "" : " · not found in that meeting, check"),
            "“" + s.Quote + "”",
            s.Found ? "" : "",
            s.Found ? ok : warn)).ToList();
        var moments = answer.Passages.Select(MomentItem.From).ToList();
        Moments.ItemsSource = moments;
        MomentsHeader.Visibility = moments.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        MomentsHeader.Text = $"Matching moments ({moments.Count})";
    }

    private void OnOpenMoment(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is MomentItem { ConversationId: > 0 } m)
        {
            App.CurrentApp.OpenPage("Meetings", new MeetingLink(m.ConversationId, m.LineId));
        }
    }
}
