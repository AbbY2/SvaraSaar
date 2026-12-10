using System.Globalization;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SvaraSaar.Ai;
using SvaraSaar.Core.Model;

namespace SvaraSaar.App.Pages;

/// <summary>One promise on the Commitments page.</summary>
public sealed record CommitmentItem(string Title, string State, string Meta, string Evidence, Brush StateBrush)
{
    public static CommitmentItem From(Commitment c, DateOnly today)
    {
        var meta = new List<string>();
        if (c.Counterparty.Length > 0)
        {
            meta.Add((c.ByMe ? "to " : "by ") + c.Counterparty);
        }

        meta.Add((c.Todo.ConversationId is null ? "added on " : "from " + (c.Meeting ?? "a meeting") + " on ") + c.MadeOn.ToString("d MMM", CultureInfo.CurrentCulture));
        meta.Add($"T{c.Todo.Id}");
        if (c.Todo.Priority != Priorities.None)
        {
            meta.Insert(0, c.Todo.Priority);
        }

        Brush brush = c.State switch
        {
            CommitmentState.Overdue => (Brush)Application.Current.Resources["SvLiveBrush"],
            CommitmentState.DueSoon or CommitmentState.Stale => (Brush)Application.Current.Resources["SvWaitBrush"],
            CommitmentState.Kept => new SolidColorBrush(Windows.UI.Color.FromArgb(255, 22, 163, 74)),
            _ => new SolidColorBrush(Colors.Gray),
        };
        return new CommitmentItem(c.Todo.Title, c.StateText(today), " · " + string.Join(" · ", meta),
            string.IsNullOrWhiteSpace(c.Todo.Evidence) ? "" : $"“{c.Todo.Evidence}”", brush);
    }

    public override string ToString() => $"{Title}, {State}{Meta}";
}

/// <summary>Commitments tracker (v2): what you promised, what you are owed, and the weekly digest.</summary>
public sealed partial class CommitmentsPage : HostPage
{
    public CommitmentsPage()
    {
        InitializeComponent();
    }

    protected override void Refresh()
    {
        var v = Host!.Commitments();
        var mine = v.MadeByMe.Select(c => CommitmentItem.From(c, v.Today)).ToList();
        var owed = v.MadeToMe.Select(c => CommitmentItem.From(c, v.Today)).ToList();
        Mine.ItemsSource = mine;
        Owed.ItemsSource = owed;
        MineEmpty.Visibility = Show(mine.Count == 0);
        OwedEmpty.Visibility = Show(owed.Count == 0);
        MineHeader.Text = $"Promises you made ({mine.Count})";
        OwedHeader.Text = $"Promised to you ({owed.Count})";
        StatMine.Text = mine.Count.ToString(CultureInfo.CurrentCulture);
        StatOverdue.Text = v.Overdue.ToString(CultureInfo.CurrentCulture);
        StatOwed.Text = owed.Count.ToString(CultureInfo.CurrentCulture);
        StatKept.Text = v.KeptThisWeek.Count.ToString(CultureInfo.CurrentCulture);
    }

    private void OnLastWeek(object sender, RoutedEventArgs e) => _ = ShowDigest(lastWeek: true);

    private void OnThisWeek(object sender, RoutedEventArgs e) => _ = ShowDigest(lastWeek: false);

    private async Task ShowDigest(bool lastWeek)
    {
        var markdown = Host!.CommitmentDigest(lastWeek);
        var box = new TextBox { AcceptsReturn = true, Text = markdown, TextWrapping = TextWrapping.Wrap, IsReadOnly = true, MinHeight = 340, MaxHeight = 520 };
        var dialog = new ContentDialog
        {
            Title = lastWeek ? "Last week's commitments" : "This week so far",
            Content = box,
            PrimaryButtonText = "Copy as Markdown",
            CloseButtonText = "Close",
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
            package.SetText(markdown);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
        }
    }
}
