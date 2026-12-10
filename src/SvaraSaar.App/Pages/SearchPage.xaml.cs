using Microsoft.UI.Xaml.Controls;

namespace SvaraSaar.App.Pages;

public sealed partial class SearchPage : HostPage
{
    public SearchPage()
    {
        InitializeComponent();
    }

    private void OnSearch(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        var hits = Host!.Ui.Conversations.Search(args.QueryText, 100).Select(HitItem.From).ToList();
        Results.ItemsSource = hits;
        Empty.Visibility = Show(hits.Count == 0 && args.QueryText.Trim().Length > 0);
    }

    private async void OnOpenHit(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not HitItem hit)
        {
            return;
        }

        if (Host!.ConversationOf(hit.Source, hit.Id) is { } conversation)
        {
            App.CurrentApp.OpenPage("Meetings", new MeetingLink(conversation, hit.Source == "segment" ? hit.Id : null));
        }
        else
        {
            await new ContentDialog
            {
                Title = "Not from a meeting",
                Content = "This was not part of a recorded conversation (for example a to-do you added yourself).",
                CloseButtonText = "OK",
                XamlRoot = XamlRoot,
            }.ShowAsync();
        }
    }
}
