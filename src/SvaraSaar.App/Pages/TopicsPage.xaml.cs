using Microsoft.UI.Xaml.Controls;

namespace SvaraSaar.App.Pages;

public sealed partial class TopicsPage : HostPage
{
    public TopicsPage()
    {
        InitializeComponent();
    }

    protected override void Refresh()
    {
        var topics = Host!.Ui.Notes.RecentTopics(200).Select(TopicItem.From).ToList();
        TopicList.ItemsSource = topics;
        Empty.Visibility = Show(topics.Count == 0);
        if (topics.Count > 0)
        {
            TopicList.SelectedIndex = 0;
        }
    }

    private void OnSelect(object sender, SelectionChangedEventArgs e)
    {
        if (TopicList.SelectedItem is not TopicItem item || Host!.Ui.Notes.GetTopicDetail(item.Id) is not { } detail)
        {
            return;
        }

        DetailTitle.Text = detail.Topic.Title;
        DetailMeta.Text = $"{item.Meta} · {detail.Updates.Count} dated section(s) · {detail.Notes.Count} note(s)";
        Sections.ItemsSource = detail.Updates.Reverse().Select(SectionItem.From).ToList();   // newest first
        var todos = detail.Todos.Select(TodoItem.From).ToList();
        LinkedTodos.ItemsSource = todos;
        LinkedHeader.Visibility = Show(todos.Count > 0);
        var others = (TopicList.ItemsSource as List<TopicItem>)?.Where(t => t.Id != item.Id).ToList() ?? [];
        MergeTarget.ItemsSource = others;
        MergePanel.Visibility = Show(others.Count > 0);
        var inTeam = Host.TeamState() is not null;
        ShareButton.Visibility = Show(inTeam);
        _loadingShare = true;
        ShareButton.IsChecked = inTeam && Host.IsTopicShared(item.Id);
        _loadingShare = false;
    }

    private bool _loadingShare;

    /// <summary>Share this topic with the team (summary, points, notes, to-dos; never the transcript), or stop.</summary>
    private async void OnShare(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (_loadingShare || TopicList.SelectedItem is not TopicItem item)
        {
            return;
        }

        var share = ShareButton.IsChecked == true;
        ShareButton.IsEnabled = false;
        try
        {
            await Host!.ShareTopicAsync(item.Id, share).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ShareButton.IsChecked = !share;
            await new ContentDialog { Title = "Could not update the team", Content = ex.Message, CloseButtonText = "OK", XamlRoot = XamlRoot }.ShowAsync();
        }
        finally
        {
            ShareButton.IsEnabled = true;
        }
    }

    private void OnMerge(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (TopicList.SelectedItem is not TopicItem source || MergeTarget.SelectedItem is not TopicItem target)
        {
            return;
        }

        Host!.Ui.Notes.MergeTopics(source.Id, target.Id);
        Host.Events.Log("topic_merged", $"#{source.Id} {source.Title} -> #{target.Id} (by you)");
        SafeRefresh();
    }
}
